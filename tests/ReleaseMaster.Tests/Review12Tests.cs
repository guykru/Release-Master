using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Gesamtprüfung vom 22.12.2026: eigenes Passwort nach Startpasswort, Wiederherstellen mit zweiter Person,
/// Verteilen nach erneutem Go, Bremse am echten Konto, Betreff ohne Steuerzeichen, Wortsuche, schmale Abfragen.</summary>
public sealed class Review12Tests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    private const string Start = "start-passwort-vom-admin", Own = "mein-eigenes-passwort-1";

    // Ohne CAST(… AS TEXT): das kennt SQL Server für bigint nicht.
    private long UserId(string login) => _app.OpenDb().Query($"SELECT id FROM users WHERE login='{login}'", r => r.GetInt64(0)).Single();

    private static Task<HttpResponseMessage> Login(HttpClient c, string login, string password, string? @new = null) =>
        c.PostAsJsonAsync("/api/auth/login", new { login, password, @new });

    [Fact]
    public async Task Startpasswort_gibt_keine_Sitzung_bis_ein_eigenes_gewaehlt_ist()
    {
        var admin = _app.Admin();
        (await admin.PostAsJsonAsync("/api/users", new { login = "neu", display = "Neu", roles = new[] { "Autor" }, password = Start })).EnsureSuccessStatusCode();
        Assert.Equal("admin", _app.Strings("SELECT password_by FROM users WHERE login='neu'").Single());

        var c = _app.CreateClient();
        var first = await Login(c, "neu", Start);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.True((await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mustChange").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);

        // Dasselbe oder ein zu kurzes Passwort gilt nicht als eigenes.
        Assert.Equal(HttpStatusCode.BadRequest, (await Login(c, "neu", Start, Start)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Login(c, "neu", Start, "kurz")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
        // Ohne das richtige Startpasswort lässt sich auch kein neues setzen.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(c, "neu", "falsch-falsch-falsch", Own)).StatusCode);

        (await Login(c, "neu", Start, Own)).EnsureSuccessStatusCode();
        Assert.Equal("neu", (await c.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("login").GetString());
        Assert.Equal("", _app.Strings("SELECT password_by FROM users WHERE login='neu'").Single());
        Assert.Contains(_app.Strings("SELECT detail FROM audit WHERE user='neu' AND action='Passwort geändert'"), d => d.Contains("gesetzt von admin"));

        // Das Startpasswort gilt nicht mehr, das eigene ohne weiteren Schritt.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(_app.CreateClient(), "neu", Start)).StatusCode);
        var again = await Login(_app.CreateClient(), "neu", Own);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal("", await again.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Zuruecksetzen_durch_Administrator_verlangt_wieder_ein_eigenes_Passwort()
    {
        var admin = _app.Admin();
        _app.As("leserin", "Leser").Dispose();
        var id = UserId("leserin");
        (await admin.PostAsJsonAsync($"/api/users/{id}/password", new { @new = Start })).EnsureSuccessStatusCode();

        var c = _app.CreateClient();
        Assert.True((await (await Login(c, "leserin", Start)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mustChange").GetBoolean());
        (await Login(c, "leserin", Start, Own)).EnsureSuccessStatusCode();
        // Selbst geändert (Mein Konto): kein erneuter Schritt.
        (await c.PostAsJsonAsync("/api/auth/password", new { current = Own, @new = Own + "-2" })).EnsureSuccessStatusCode();
        Assert.Equal("", await (await Login(_app.CreateClient(), "leserin", Own + "-2")).Content.ReadAsStringAsync());

        // Das eigene Passwort setzt ein Administrator ohne den Schritt.
        var adminId = UserId("admin");
        (await admin.PostAsJsonAsync($"/api/users/{adminId}/password", new { @new = Own })).EnsureSuccessStatusCode();
        Assert.Equal("", _app.Strings("SELECT password_by FROM users WHERE login='admin'").Single());
    }

    private static async Task<string> Checked(HttpClient admin)
    {
        var dl = await admin.PostAsJsonAsync("/api/backup/download", new { password = "sicherung-passwort-1" });
        dl.EnsureSuccessStatusCode();
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/backup/restore/check") { Content = new ByteArrayContent(await dl.Content.ReadAsByteArrayAsync()) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        req.Headers.Add("X-Backup-Password", "sicherung-passwort-1");
        var check = await admin.SendAsync(req);
        check.EnsureSuccessStatusCode();
        return (await check.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
    }

    private static async Task<string[]> Names(HttpClient c) =>
        (await c.GetFromJsonAsync<JsonElement>("/api/releases")).EnumerateArray().Select(r => r.GetProperty("name").GetString()!).ToArray();

    [Fact]
    public async Task Wiederherstellen_braucht_die_zweite_administrierende_Person()
    {
        var admin = _app.Admin();
        var zweite = _app.As("zweite", "Administrator");
        await Flow.Release(admin, "Gesichert");
        var token = await Checked(admin);
        await Flow.Release(admin, "Danach");

        var asked = await admin.PostAsJsonAsync("/api/backup/restore", new { token, confirm = "WIEDERHERSTELLEN" });
        Assert.Equal(HttpStatusCode.OK, asked.StatusCode);
        Assert.True((await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("waiting").GetBoolean());
        Assert.Equal(2, (await Names(admin)).Length);
        Assert.Contains(_app.Strings("SELECT detail FROM audit WHERE action='Wiederherstellen beantragt'"), d => d.Contains("zweite administrierende Person"));

        // Beide sehen den Antrag; wer ihn gestellt hat, kann ihn nicht selbst bestätigen.
        Assert.True((await admin.GetFromJsonAsync<JsonElement>("/api/backup/restore/request")).GetProperty("mine").GetBoolean());
        var seen = await zweite.GetFromJsonAsync<JsonElement>("/api/backup/restore/request");
        Assert.False(seen.GetProperty("mine").GetBoolean());
        Assert.Equal("admin", seen.GetProperty("by").GetString());
        Assert.Equal(1, seen.GetProperty("releases").GetInt32());
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync("/api/backup/restore/request/confirm", new { confirm = "WIEDERHERSTELLEN" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await zweite.PostAsJsonAsync("/api/backup/restore/request/confirm", new { confirm = "ja" })).StatusCode);
        Assert.Equal(2, (await Names(admin)).Length);

        (await zweite.PostAsJsonAsync("/api/backup/restore/request/confirm", new { confirm = "WIEDERHERSTELLEN", request = seen.GetProperty("request").GetString() })).EnsureSuccessStatusCode();
        Assert.Equal(["Gesichert"], await Names(admin));
        Assert.Contains(_app.Strings("SELECT user FROM audit WHERE action LIKE 'Sicherung wiederhergestellt%' OR detail LIKE '%beantragt von admin%'"), u => u.Contains("zweite"));
        Assert.False((await admin.GetFromJsonAsync<JsonElement>("/api/backup/restore/request")).GetProperty("waiting").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await zweite.PostAsJsonAsync("/api/backup/restore/request/confirm", new { confirm = "WIEDERHERSTELLEN" })).StatusCode);
    }

    [Fact]
    public async Task Antrag_zum_Wiederherstellen_laesst_sich_ablehnen_und_Leser_sehen_ihn_nicht()
    {
        var admin = _app.Admin();
        var zweite = _app.As("zweite", "Administrator");
        await Flow.Release(admin, "Bleibt");
        var token = await Checked(admin);
        (await admin.PostAsJsonAsync("/api/backup/restore", new { token, confirm = "WIEDERHERSTELLEN" })).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Forbidden, (await _app.As("nur-leser", "Leser").GetAsync("/api/backup/restore/request")).StatusCode);
        (await zweite.DeleteAsync("/api/backup/restore/request")).EnsureSuccessStatusCode();
        Assert.False((await admin.GetFromJsonAsync<JsonElement>("/api/backup/restore/request")).GetProperty("waiting").GetBoolean());
        Assert.Single(_app.Strings("SELECT user FROM audit WHERE action='Wiederherstellen abgelehnt'"), "zweite");
        Assert.Equal(["Bleibt"], await Names(admin));
    }

    [Fact]
    public async Task Empfaenger_einer_frueheren_Fassung_gelten_als_offen()
    {
        var (rid, _) = await Flow.SealedRelease(_app, "Neu versiegelt");
        var admin = _app.Admin();
        (await admin.PostAsJsonAsync($"/api/releases/{rid}/recipients", new { name = "A. Steiner", email = "a.steiner@musterbank.example", audience = "fach" })).EnsureSuccessStatusCode();
        (await admin.PostAsync($"/api/releases/{rid}/send", null)).EnsureSuccessStatusCode();
        var before = (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/recipients"))[0];
        Assert.NotEqual("", before.GetProperty("sentAt").GetString());
        Assert.False(before.GetProperty("earlier").GetBoolean());

        // Eine neue Fassung (wie nach Wiederöffnen und erneutem Go): der Versand der alten zählt nicht mehr.
        _app.Sql($"INSERT INTO seals(release_id, version, ts, approved_by, content, hash, prev_hash) SELECT release_id, '1.1', ts, approved_by, content, 'neu', hash FROM seals WHERE release_id={rid}");
        var after = (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/recipients"))[0];
        Assert.Equal("", after.GetProperty("sentAt").GetString());
        Assert.Equal("", after.GetProperty("ackAt").GetString());
        Assert.True(after.GetProperty("earlier").GetBoolean());
    }

    [Fact]
    public void Bremse_zaehlt_am_Konto_nicht_an_der_Schreibweise()
    {
        // SQL Server findet «ａdmin» (volle Breite) als «admin»: beide Schreibweisen treffen denselben Zähler.
        Assert.Equal("admin", LoginThrottle.KeyFor("admin", "ａdmin"));
        Assert.Equal("admin", LoginThrottle.KeyFor(null, "ａdmin"));
        var t = new LoginThrottle();
        for (var i = 0; i < 5; i++) t.Fail("user:" + LoginThrottle.KeyFor(null, i % 2 == 0 ? "ａdmin" : "ADMIN"));
        Assert.True(t.Blocked("user:" + LoginThrottle.KeyFor("admin", "admin")));
    }

    [Fact]
    public void Betreff_mit_Zeilenumbruch_bricht_den_Versand_nicht_ab()
    {
        using var data = new TempData();
        var pickup = Path.Combine(data.Dir, "mail");
        Directory.CreateDirectory(pickup);
        data.Db.Write(tx => { tx.SetSetting("Mail:From", "release@musterbank.example"); tx.SetSetting("Mail:PickupDirectory", pickup); return 0; });
        new Mailer(data.Db, new ConfigurationBuilder().Build()).Send("a.steiner@musterbank.example", "Release «Kern\r\nbank»\tQ4", "Text");
        var mail = File.ReadAllText(Directory.GetFiles(pickup).Single());
        Assert.Contains("Subject:", mail);
    }

    [Theory]
    [InlineData("Störung im E-Banking Portal seit 08:00", "E-Banking Portal", true)]
    [InlineData("störung im e-banking portal", "E-Banking Portal", true)]
    [InlineData("Neues E-Banking Portal2 geplant", "E-Banking Portal", false)]
    [InlineData("XE-Banking Portal", "E-Banking Portal", false)]
    [InlineData("Update (SAP).", "SAP", true)]
    [InlineData("SAPUI5 Update", "SAP", false)]
    [InlineData("C++ Laufzeit [neu]", "C++ Laufzeit [neu]", true)]
    public void Wortsuche_findet_nur_ganze_Namen(string text, string name, bool expected)
    {
        Assert.Equal(expected, WordMatch.Has(text, name));
        Assert.Equal(expected, WordMatch.Has(text, name));
    }

    [Fact]
    public async Task Releaseliste_zaehlt_Luecken_und_Risiko_wie_die_Eintraege()
    {
        var admin = _app.Admin();
        var rid = await Flow.Release(admin, "Schmal");
        await Flow.Entry(admin, rid);
        await Flow.Entry(admin, rid, new { category = "Fehlerbehebung", title = "Ohne Angaben", description = "x" });
        var row = (await admin.GetFromJsonAsync<JsonElement>("/api/releases")).EnumerateArray().Single(r => r.GetProperty("id").GetInt64() == rid);
        var entries = (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/entries")).EnumerateArray().ToList();
        Assert.Equal(2, row.GetProperty("entries").GetInt32());
        Assert.Equal(4, row.GetProperty("gaps").GetInt32());
        Assert.Equal("Hoch", row.GetProperty("risk").GetString());
        Assert.Equal(entries.Count, row.GetProperty("entries").GetInt32());
    }
}
