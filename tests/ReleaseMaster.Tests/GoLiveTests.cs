using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ReleaseMaster.Api;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

public sealed class AnnounceRuleTests
{
    private static readonly DateOnly Today = new(2026, 12, 8);
    private static SentAnnouncement S(string kind, string planned, int lead) => new(kind, planned, lead, "", 1);

    [Theory]
    [InlineData("2026-12-20", null)]     // 12 Tage vorher: noch nichts
    [InlineData("2026-12-15", "T-7")]    // genau 7 Tage vorher
    [InlineData("2026-12-12", "T-7")]    // zu spät angelegt: die Wochenankündigung geht trotzdem
    [InlineData("2026-12-09", "T-1")]    // morgen: nur noch die Ankündigung für morgen
    [InlineData("2026-12-08", null)]     // heute oder vorbei: keine Vorankündigung mehr
    public void Faellig_nach_Abstand(string planned, string? kind) =>
        Assert.Equal(kind, Announce.Due(Today, planned, [7, 1], [])?.Kind);

    [Fact]
    public void Schon_verschickt_wird_nicht_wiederholt()
    {
        Assert.Null(Announce.Due(Today, "2026-12-12", [7, 1], [S("T-7", "2026-12-12", 4)]));
        Assert.Equal("T-1", Announce.Due(Today, "2026-12-09", [7, 1], [S("T-7", "2026-12-09", 7)])?.Kind);
        // Eine spät verschickte Ankündigung (1 Tag vorher) deckt die Wochenankündigung ab.
        Assert.Null(Announce.Due(Today, "2026-12-09", [7], [S("T-1", "2026-12-09", 1)]));
    }

    [Fact]
    public void Neuer_Termin_bringt_eine_Korrektur_auch_wenn_ausgeschaltet()
    {
        var sent = new[] { S("T-7", "2026-12-12", 7) };
        Assert.Equal(Announce.Correction, Announce.Due(Today, "2026-12-30", [], sent)?.Kind);
        Assert.Null(Announce.Due(Today, "2026-12-30", [], [.. sent, S(Announce.Correction, "2026-12-30", 22)]));
    }

    [Fact]
    public void Tage_nur_aus_der_Auswahl() => Assert.Equal([7, 1], Announce.ParseDays("1, 7,3,x,7"));

    [Fact]
    public void Text_nennt_Fenster_und_Ausfall()
    {
        var r = new ReleaseRow(1, "Kernbank 2026.12", "Musterbank AG", "v1", "Entwurf", "2026-12-19");
        var e = new Entry(1, 1, "Freigegeben", "Sicherheit", "TLS 1.3", "", "", "", "Zahlungsverkehr, E-Banking", "", "", "", "Getestet", "Hoch", "Über 30 Minuten", 1, "", "");
        var m = Announce.Text("T-1", r, "06:00", "09:00", "fach", "L. Frei", [e]);
        Assert.Contains("Kernbank 2026.12", m.Subject);
        Assert.Contains("Morgen führen wir", m.Body);
        Assert.Contains("Samstag, 19.12.2026, 06:00 bis 09:00", m.Body);
        Assert.Contains("Zahlungsverkehr, E-Banking, über 30 Minuten", m.Body);
        Assert.Contains("- TLS 1.3", m.Body);
    }
}

public sealed class GoLiveTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Archivieren_erst_nach_der_Nachbetrachtung()
    {
        var (rid, approver) = await Flow.SealedRelease(_app, "Review 1");
        Assert.Equal(HttpStatusCode.Conflict, (await approver.PostAsync($"/api/releases/{rid}/archive", null)).StatusCode);
        // Ohne Beschreibung der Probleme geht «Mit Problemen» nicht.
        Assert.Equal(HttpStatusCode.BadRequest, (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Mit Problemen", issues = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Gut" })).StatusCode);
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Mit Problemen", issues = "Migration dauerte länger.", lesson = "Mehr Reserve einplanen." })).EnsureSuccessStatusCode();
        var c = await approver.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/cockpit");
        Assert.Equal("Mit Problemen", c.GetProperty("review").GetProperty("result").GetString());
        (await approver.PostAsync($"/api/releases/{rid}/archive", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).StatusCode);
        Assert.Contains("Nachbetrachtung", await _app.Admin().GetStringAsync("/api/audit"));
    }

    [Fact]
    public async Task Nachbetrachtung_erst_nach_dem_Go_und_nicht_fuer_Leser()
    {
        var admin = _app.Admin();
        var rid = await Flow.Release(admin, "Review 2");
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).StatusCode);
        var leser = _app.As("leser", "Leser");
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).StatusCode);
    }

    [Fact]
    public async Task Lehre_kommt_beim_naechsten_Release_derselben_Applikation_zurueck()
    {
        var admin = _app.Admin();
        var (old, approver) = await Flow.SealedRelease(_app, "Kernbank alt");
        var appId = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "Kernbankensystem", customer = "Musterbank AG", criticality = "hoch" }));
        var other = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "CRM", customer = "Musterbank AG", criticality = "hoch" }));
        // Verknüpfung wie vor dem Go gesetzt: nach dem Go würde sie das Release wieder öffnen.
        _app.Sql($"INSERT INTO release_apps(release_id, app_id) VALUES({old},{appId})");
        (await approver.PutAsJsonAsync($"/api/releases/{old}/review", new { result = "Erfolgreich", lesson = "Migration mit Produktionsmenge testen." })).EnsureSuccessStatusCode();

        var next = await Flow.Release(admin, "Kernbank neu", "2027-03-20");
        var unrelated = await Flow.Release(admin, "CRM neu", "2027-03-20");
        (await admin.PutAsJsonAsync($"/api/releases/{next}/apps", new { appIds = new[] { appId } })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/releases/{unrelated}/apps", new { appIds = new[] { other } })).EnsureSuccessStatusCode();

        var lessons = (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{next}/cockpit")).GetProperty("lessons");
        Assert.Equal(1, lessons.GetArrayLength());
        Assert.Equal("Migration mit Produktionsmenge testen.", lessons[0].GetProperty("text").GetString());
        Assert.Equal("Kernbankensystem", lessons[0].GetProperty("apps").GetString());
        Assert.Equal(0, (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{unrelated}/cockpit")).GetProperty("lessons").GetArrayLength());
    }

    [Fact]
    public async Task Fenster_und_Vorankuendigung_speichern_und_Vorschau()
    {
        var admin = _app.Admin();
        var rid = await Flow.Release(admin, "Ankündigung 1");
        await Flow.Entry(admin, rid);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/releases/{rid}/golive", new { windowFrom = "6 Uhr" })).StatusCode);
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/golive", new { windowFrom = "06:00", windowTo = "09:00", announce = new[] { 1, 7, 3 } })).EnsureSuccessStatusCode();
        var g = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/golive");
        Assert.Equal("06:00", g.GetProperty("windowFrom").GetString());
        Assert.Equal(2, g.GetProperty("announce").GetArrayLength());
        Assert.Contains("06:00 bis 09:00", g.GetProperty("preview").GetProperty("fach").GetProperty("body").GetString());
        var leser = _app.As("leser2", "Leser");
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.GetAsync($"/api/releases/{rid}/golive")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.PutAsJsonAsync($"/api/releases/{rid}/golive", new { announce = new[] { 7 } })).StatusCode);
    }

    [Fact]
    public async Task Vorankuendigung_geht_an_alle_Empfaenger_und_einmal()
    {
        var admin = _app.Admin();
        var dir = Path.Combine(Path.GetTempPath(), "rm-ank-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Mail:PickupDirectory"] = dir, ["Mail:From"] = "release@firma.example" })).EnsureSuccessStatusCode();
        var today = DateOnly.FromDateTime(DateTime.Now);
        var rid = await Flow.Release(admin, "Ankündigung 2", today.AddDays(5).ToString("yyyy-MM-dd"));
        await Flow.Entry(admin, rid);
        foreach (var (n, a) in new[] { ("IT", "it"), ("Fach", "fach") })
            (await admin.PostAsJsonAsync($"/api/releases/{rid}/recipients", new { name = n, email = n.ToLower() + "@firma.example", audience = a })).EnsureSuccessStatusCode();
        var db = _app.Services.GetRequiredService<Db>();
        var mailer = _app.Services.GetRequiredService<Mailer>();

        Assert.Equal(0, GoLiveApi.SendDue(db, mailer, today)); // ausgeschaltet
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/golive", new { windowFrom = "06:00", windowTo = "09:00", announce = new[] { 7, 1 } })).EnsureSuccessStatusCode();
        // Ein unbestätigter Vorschlag des Autopiloten hält die Ankündigung zurück, bis ihn eine Person bestätigt hat.
        _app.Sql($"UPDATE entries SET origin='Heat-Change · Test' WHERE release_id={rid}");
        Assert.Equal(0, GoLiveApi.SendDue(db, mailer, today));
        Assert.Equal(1, (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/golive")).GetProperty("waiting").GetInt32());
        _app.Sql($"UPDATE entries SET confirmed_at='2026-12-11T00:00:00Z' WHERE release_id={rid}");
        Assert.Equal(2, GoLiveApi.SendDue(db, mailer, today));
        Assert.Equal(0, GoLiveApi.SendDue(db, mailer, today)); // nicht doppelt
        Assert.Equal(2, Directory.GetFiles(dir, "*.eml").Length);
        Assert.Equal(2, GoLiveApi.SendDue(db, mailer, today.AddDays(4))); // 1 Tag vorher

        // Termin verschoben: Korrektur an alle.
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/planned", new { planned = today.AddDays(20).ToString("yyyy-MM-dd") })).EnsureSuccessStatusCode();
        Assert.Equal(2, GoLiveApi.SendDue(db, mailer, today.AddDays(4)));
        var sent = (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/golive")).GetProperty("sent");
        Assert.Equal(Announce.Correction, sent[2].GetProperty("kind").GetString());
        Assert.Contains("Vorankündigung verschickt", await admin.GetStringAsync("/api/audit"));
        (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Mail:PickupDirectory"] = "" })).EnsureSuccessStatusCode();
    }
}
