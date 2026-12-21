using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Auth;
using ReleaseMaster.Backup;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Gesamtprüfung vom 21.12.2026: Freigabe nur des gesehenen Stands, Teams-Adresse als Geheimnis, neuere Datenbank,
/// Kennzahlen, Zeitzone der Heat-Zeiten, Hinweis an Prüfer, Zwei-Faktor-Bremse, Kalender-Abo, Wiederherstellung.</summary>
public sealed class Review11Tests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        if (!r.IsSuccessStatusCode) throw new Exception($"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<long> Rev(HttpClient c, long rid, long eid) =>
        (await c.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/entries")).EnumerateArray().Single(e => e.GetProperty("id").GetInt64() == eid).GetProperty("rev").GetInt64();

    [Fact]
    public async Task Freigabe_gilt_nur_fuer_den_gesehenen_Stand()
    {
        var admin = _app.Admin();
        var rid = await Flow.Release(admin, "Gesehen");
        var eid = await Flow.Entry(admin, rid);
        (await admin.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" })).EnsureSuccessStatusCode();
        var pruefer = _app.As("pruefer-rev", "Prüfer");
        var seen = await Rev(pruefer, rid, eid);

        // Der Autor ändert den Eintrag, während die Prüferin ihn noch offen hat.
        var body = JsonSerializer.SerializeToElement(Flow.Complete("TLS 1.3 geändert")).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.GetString());
        body["rev"] = seen;
        (await admin.PutAsJsonAsync($"/api/entries/{eid}", body)).EnsureSuccessStatusCode();

        var stale = await pruefer.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben", rev = seen });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("In Prüfung", _app.Strings($"SELECT status FROM entries WHERE id={eid}").Single());

        (await pruefer.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben", rev = await Rev(pruefer, rid, eid) })).EnsureSuccessStatusCode();
        Assert.Equal("Freigegeben", _app.Strings($"SELECT status FROM entries WHERE id={eid}").Single());
    }

    [Fact]
    public async Task Teams_Adresse_steht_nicht_im_Audit_und_nicht_in_Sicherung_ohne_Passwort()
    {
        const string hook = "https://prod-12.westeurope.logic.azure.com/workflows/abc/triggers/manual/paths/invoke?sig=GEHEIMESIGNATUR";
        (await _app.Admin().PutAsJsonAsync("/api/settings", new Dictionary<string, string> { [Notify.Teams] = hook })).EnsureSuccessStatusCode();
        var audit = _app.Strings("SELECT detail FROM audit WHERE action='Einstellung geändert'");
        Assert.DoesNotContain(audit, d => d.Contains("GEHEIMESIGNATUR"));
        Assert.Contains(audit, d => d.Contains("prod-12.westeurope.logic.azure.com"));

        using var plain = new TempData();
        plain.Db.Write(tx => tx.SetSetting(Notify.Teams, hook));
        using var target = new TempData();
        BackupPreview Check(string? pw)
        {
            var file = Path.Combine(plain.Dir, "t.rmbackup");
            using (var f = File.Create(file)) Backups.Create(plain.Db, plain.Dir, f, pw);
            using var r = File.OpenRead(file);
            return Backups.Check(r, pw, Backups.WorkDir(target.Dir));
        }
        string? Stored(BackupPreview p) =>
            new Db(p.DbPath, pooling: false).Query("SELECT value FROM settings WHERE key=$a", r => r.GetString(0), Notify.Teams).FirstOrDefault();
        Assert.Null(Stored(Check(null)));
        Assert.Equal(hook, Stored(Check("sicherungs-passwort")));
        // Der laufende Stand behält die Adresse.
        Assert.Equal(hook, plain.Db.Query("SELECT value FROM settings WHERE key=$a", r => r.GetString(0), Notify.Teams).Single());
    }

    [Fact]
    public void Aeltere_App_startet_nicht_auf_neuerer_SQLite_Datenbank()
    {
        using var d = new TempData();
        d.Db.Write(tx => { tx.Exec($"PRAGMA user_version = {Db.SchemaVersion + 1}"); return 0; });
        var e = Assert.Throws<InvalidOperationException>(() => new Db(Path.Combine(d.Dir, "releasemaster.db"), pooling: false).Init());
        Assert.Contains("Bitte zuerst aktualisieren", e.Message);
    }

    [Fact]
    public async Task Kennzahlen_zaehlen_Rollback_beim_Go_Live_und_Releases_vom_Rhythmus()
    {
        var (rid, approver) = await Flow.SealedRelease(_app, "Rollback ohne Nachbetrachtung");
        _app.OpenDb().Write(tx => { tx.Audit("admin", "Rollback ausgelöst", $"Release #{rid}: Login geht nicht"); return 0; });
        // Wie ein Release, das der Rhythmus angelegt hat (anderer Audit-Text als «Release erstellt»).
        _app.Tamper("audit", $"UPDATE audit SET action='Release vom Rhythmus angelegt' WHERE action='Release erstellt' AND detail LIKE '#{rid} %'");

        var k = await approver.GetFromJsonAsync<JsonElement>("/api/kpi");
        Assert.Equal(1, k.GetProperty("now").GetProperty("rolledBack").GetInt32());
        Assert.Equal(0, k.GetProperty("now").GetProperty("medianLead").GetInt32());
        Assert.Single(k.GetProperty("rollbacks").EnumerateArray());
        var row = Assert.Single(Kpi.Load(_app.OpenDb()));
        Assert.Equal("Zurückgerollt (Nachbetrachtung offen)", Kpi.ResultText(row));
        Assert.NotNull(row.LeadDays);
    }

    [Fact]
    public void Heat_Zeiten_ohne_Zone_gelten_in_der_Zeitzone_der_App()
    {
        // Zürich im Winter: UTC+1. Unabhängig davon, in welcher Zone der Server läuft.
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 22, 30, 0, TimeSpan.Zero), Autopilot.ParseTime("21.12.2026 23:30"));
        Assert.Equal(new DateOnly(2026, 12, 21), Autopilot.ParseDate("21.12.2026 23:30"));
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 23, 30, 0, TimeSpan.Zero), Autopilot.ParseTime("2026-12-21T23:30:00Z"));
        Assert.Equal(new DateOnly(2026, 12, 22), Autopilot.ParseDate("2026-12-21T23:30:00Z"));
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 22, 0, 0, TimeSpan.Zero), Autopilot.ParseTime("2026-12-21T23:00:00+01:00"));
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 23, 0, 0, TimeSpan.Zero), Hypercare.DayStart(new DateOnly(2026, 12, 15)));
    }

    [Fact]
    public async Task Pruefer_erfahren_wenn_eine_Freigabe_durch_Aendern_aufgehoben_wird()
    {
        var dir = Path.Combine(_app.DataDir, "notify-again");
        Directory.CreateDirectory(dir);
        var admin = _app.Admin();
        (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string>
            { ["Mail:PickupDirectory"] = dir, ["Mail:From"] = "release@dienstleister.example", [Notify.ReviewMail] = "an" })).EnsureSuccessStatusCode();
        var pruefer = _app.As("again-pruefer", "Prüfer");
        _app.Sql("UPDATE users SET email='pruefer@bank.example' WHERE login='again-pruefer'");
        var rid = await Flow.Release(admin, "Wieder prüfen");
        var eid = await Flow.Entry(admin, rid);
        (await admin.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" })).EnsureSuccessStatusCode();
        (await pruefer.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben" })).EnsureSuccessStatusCode();
        for (var i = 0; i < 50 && Directory.GetFiles(dir, "*.eml").Length == 0; i++) await Task.Delay(100);
        foreach (var f in Directory.GetFiles(dir, "*.eml")) File.Delete(f);

        // Ein Testnachweis-Text wird ergänzt: Die Freigabe fällt weg, die Prüferin bekommt Bescheid.
        (await admin.PostAsJsonAsync($"/api/entries/{eid}/special-test", new { hint = "Login mit Hardware-Token testen" })).EnsureSuccessStatusCode();
        Assert.Equal("In Prüfung", _app.Strings($"SELECT status FROM entries WHERE id={eid}").Single());
        string[] files = [];
        for (var i = 0; i < 50 && files.Length == 0; i++) { await Task.Delay(100); files = Directory.GetFiles(dir, "*.eml"); }
        var raw = File.ReadAllText(Assert.Single(files));
        var eml = raw + PasswordResetTests.Decode(raw);
        Assert.Contains("pruefer@bank.example", eml);
        Assert.Contains("Freigabe ist aufgehoben", eml);
    }

    [Fact]
    public async Task Teams_im_eigenen_Netz_wird_nie_angesprochen()
    {
        Assert.NotNull(await Notifier.InternalTarget("https://127.0.0.1/hook"));
        Assert.NotNull(await Notifier.InternalTarget("https://10.1.2.3:8443/hook"));
        Assert.NotNull(await Notifier.InternalTarget("https://[::1]/hook"));
        Assert.Null(await Notifier.InternalTarget("https://203.0.113.5/hook"));
    }

    [Fact]
    public void Falsche_Zwei_Faktor_Codes_sperren_immer_laenger()
    {
        var t = new LoginThrottle();
        for (var i = 1; i < LoginThrottle.CodeTries; i++) Assert.Null(t.CodeFail("user:x"));
        var first = t.CodeFail("user:x");
        Assert.NotNull(first);
        Assert.InRange((first!.Value - DateTime.UtcNow).TotalMinutes, 4, 6);
        Assert.NotNull(t.CodeBlockedUntil("user:x"));
        for (var i = 1; i < LoginThrottle.CodeTries; i++) t.CodeFail("user:x");
        Assert.InRange((t.CodeFail("user:x")!.Value - DateTime.UtcNow).TotalMinutes, 9, 11);
        for (var round = 0; round < 30; round++) for (var i = 0; i < LoginThrottle.CodeTries; i++) t.CodeFail("user:x");
        Assert.InRange((t.CodeBlockedUntil("user:x")!.Value - DateTime.UtcNow).TotalHours, 23.9, 24.1);
        t.CodeSuccess("user:x");
        Assert.Null(t.CodeBlockedUntil("user:x"));
    }

    [Fact]
    public async Task Kalender_Abo_endet_mit_neuem_Passwort_und_gilt_waehrend_der_Demo()
    {
        var anon = _app.CreateClient();
        var autor = _app.As("kal-autor", "Autor");
        var url = (await Json(await autor.PostAsync("/api/calendar/feed", null))).GetProperty("url").GetString()!;
        var path = new Uri(url).AbsolutePath;
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync(path)).StatusCode);

        // Während einer Demo liefert der echte Link weiter, und in der Demo lässt sich kein Abo einrichten oder beenden.
        var admin = _app.Admin();
        (await admin.PostAsJsonAsync("/api/demo/start", new { confirm = "DEMO" })).EnsureSuccessStatusCode();
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync("/api/calendar/feed", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync("/api/calendar/feed")).StatusCode);
        }
        finally { (await admin.PostAsJsonAsync("/api/demo/stop", new { confirm = "DEMO" })).EnsureSuccessStatusCode(); }

        (await autor.PostAsJsonAsync("/api/auth/password", new { current = AppFactory.Password, @new = "ein-ganz-neues-passwort" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync(path)).StatusCode);
    }

    [Fact]
    public void Vorschau_nennt_Zwei_Faktor_Konten()
    {
        using var source = new TempData();
        source.Db.Write(tx => { tx.Exec("INSERT INTO users(login, display, roles, totp_secret) VALUES('tf', 'TF', 'Leser', 'verschluesselt')"); return 0; });
        using var target = new TempData();
        var file = Path.Combine(source.Dir, "t.rmbackup");
        using (var f = File.Create(file)) Backups.Create(source.Db, source.Dir, f, "sicherungs-passwort");
        using var r = File.OpenRead(file);
        var p = Backups.Check(r, "sicherungs-passwort", Backups.WorkDir(target.Dir));
        Assert.False(p.OwnServer);
        Assert.Equal(1, p.TotpUsers);
    }

    [Fact]
    public async Task Oberflaeche_rechnet_heute_nicht_in_UTC()
    {
        var js = await Frontend.AppJs(_app.Admin());
        Assert.DoesNotContain("toISOString().slice(0, 10)", js);
    }
}
