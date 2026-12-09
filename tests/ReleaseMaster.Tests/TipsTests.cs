using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Regeln für die Tipps und die KI-Hilfen dazu: ohne Sprachmodell erkannt, Daten maskiert, Antworten streng geprüft.</summary>
public sealed class TipsRuleTests
{
    private static readonly List<(string, string, string)> Freeze = [("2026-12-20", "2027-01-05", "Jahresende")];

    [Fact]
    public void Naechster_freier_Tag_nach_Freeze_am_Wartungstag()
    {
        var d = Tips.NextFreeDay(new DateOnly(2026, 12, 22), Freeze, ["Sa"]);
        Assert.Equal(new DateOnly(2027, 1, 9), d);
    }

    [Fact]
    public void Naechster_freier_Tag_ohne_Wartungstag_Montag_bis_Freitag()
    {
        var d = Tips.NextFreeDay(new DateOnly(2026, 12, 22), Freeze, []);
        Assert.Equal(new DateOnly(2027, 1, 6), d);
    }

    [Theory]
    [InlineData("Resolved", false)]
    [InlineData("Geschlossen", false)]
    [InlineData("Cancelled", false)]
    [InlineData("Active", true)]
    [InlineData("In Bearbeitung", true)]
    [InlineData("", false)]
    public void Incident_offen(string status, bool open) => Assert.Equal(open, Tips.IncidentOpen(status));

    private static Entry E(long id, string title, string reference = "") =>
        new(id, 1, Statuses.Draft, "Neu", title, "", "", "", "", reference, "", "", "", "", "", 1, "", "");

    [Fact]
    public void Doppelt_gleiches_Ticket_oder_gleicher_Titel()
    {
        Assert.Contains("Change 4711", Tips.Duplicates([E(1, "A", "CHG 4711"), E(2, "B", "4711")])!.Value.Why);
        Assert.Equal("haben denselben Titel", Tips.Duplicates([E(1, "Neues  Login"), E(2, "neues login")])!.Value.Why);
        Assert.Null(Tips.Duplicates([E(1, "Login", "4711"), E(2, "Logout", "4712")]));
        // Ein Incident und ein Change mit gleicher Nummer sind nicht dasselbe.
        Assert.Null(Tips.Duplicates([E(1, "Login", "INC 4711"), E(2, "Logout", "4711")]));
    }

    [Fact]
    public void Maskieren_Personen_Mail_Telefon_gleiche_Person_gleicher_Platzhalter()
    {
        var m = new AiHelp.Masker(["Anna Muster", "amuster", "Beat"]);
        var s = m.Mask("Anna Muster (amuster) und Beat, Fragen an anna@bank.ch oder 044 123 45 67. Beatrix bleibt, anna muster auch maskiert.");
        Assert.DoesNotContain("Anna", s);
        Assert.DoesNotContain("amuster", s);
        Assert.DoesNotContain("@", s);
        Assert.DoesNotContain("123 45", s);
        Assert.Contains("Beatrix", s);
        Assert.Contains("Person 1 (Person 2) und Person 3", s);
        Assert.EndsWith("Person 1 auch maskiert.", s);
        Assert.Equal(6, m.Count);
    }

    [Fact]
    public void Regeln_finden_Personen_Server_Tickets_und_scharfes_s()
    {
        var issues = AiHelp.CheckRules("Anna Muster hat srv-core01.bank.local und 10.1.2.3 umgestellt (CHG-4711). Grösse: Straße.", ["Anna Muster"]);
        var texts = issues.Select(i => i.Text).ToList();
        Assert.Contains("Anna Muster", texts);
        Assert.Contains("10.1.2.3", texts);
        Assert.Contains("CHG-4711", texts);
        Assert.Contains("ß", texts);
        Assert.Contains(issues, i => i.Reason.Contains("Server"));
        Assert.All(issues, i => Assert.Equal("Regel", i.Source));
        Assert.Empty(AiHelp.CheckRules("Zahlungen ab CHF 50 000 brauchen neu zwei Personen.", ["Anna Muster"]));
    }

    [Fact]
    public void KI_Funde_nur_wenn_die_Stelle_im_Text_steht()
    {
        const string sent = "Das SSO via SAML wird auf OIDC migriert.";
        var answer = """Gerne: ```json {"issues":[{"text":"SAML","reason":"Fachbegriff","suggestion":"Anmeldung"},{"text":"Kerberos","reason":"erfunden","suggestion":"x"},{"text":"OIDC","reason":"Abkürzung ß","suggestion":"neue Anmeldung"}]} ```""";
        var list = AiHelp.ParseCheck(answer, sent);
        Assert.Equal(["SAML", "OIDC"], list.Select(i => i.Text));
        Assert.Equal("Abkürzung ss", list[1].Reason);
        Assert.Empty(AiHelp.ParseCheck("kein JSON", sent));
    }

    [Fact]
    public void Felder_nur_aus_den_Listen()
    {
        var h = AiHelp.ParseFields("""{"category":"sicherheit","impactLevel":"Riesig","downtime":"Keine","reason":"TLS"}""")!;
        Assert.Equal("Sicherheit", h.Category);
        Assert.Equal("", h.ImpactLevel);
        Assert.Equal("Keine", h.Downtime);
        Assert.Null(AiHelp.ParseFields("""{"category":"Erfunden"}"""));
    }

    [Fact]
    public void Heat_nur_gesendete_Nummern()
    {
        List<(string, string, string)> sent = [("4711", "Firewall", ""), ("4712", "Portal", "")];
        var hints = AiHelp.ParseHeat("""{"changes":[{"number":"04711","reason":"passt"},{"number":"9999","reason":"erfunden"},{"number":4712,"reason":"auch"},{"number":"4711"}]}""", sent);
        Assert.Equal(["4711", "4712"], hints.Select(h => h.Number));
        Assert.Equal("Firewall", hints[0].Subject);
    }
}

public sealed class TipsApiTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    private static string Day(int fromToday) => DateTime.Now.Date.AddDays(fromToday).ToString("yyyy-MM-dd");

    private async Task<JsonElement> Tips(HttpClient c) => await c.GetFromJsonAsync<JsonElement>("/api/tips");
    private static List<JsonElement> Of(JsonElement t, string kind) => t.GetProperty("tips").EnumerateArray().Where(x => x.GetProperty("kind").GetString() == kind).ToList();

    [Fact]
    public async Task Freeze_Tipp_mit_Verschieben_und_Rueckgaengig()
    {
        var admin = _app.Admin();
        (await admin.PostAsJsonAsync("/api/freezes", new { name = "Jahresende", start = Day(1), end = Day(10) })).EnsureSuccessStatusCode();
        var rid = await Flow.Release(admin, "Im Freeze", Day(5));
        var tip = Of(await Tips(admin), "freeze").Single();
        Assert.True(tip.GetProperty("important").GetBoolean());
        Assert.Contains("Jahresende", tip.GetProperty("title").GetString());
        var fix = tip.GetProperty("fix");
        var target = fix.GetProperty("do").GetProperty("body").GetProperty("planned").GetString()!;
        Assert.True(string.CompareOrdinal(target, Day(10)) > 0);
        Assert.Equal(Day(5), fix.GetProperty("undo").GetProperty("body").GetProperty("planned").GetString());
        // Die Oberfläche ruft die gewohnte Schnittstelle auf; danach ist der Tipp weg.
        (await admin.PutAsJsonAsync(fix.GetProperty("do").GetProperty("url").GetString(), new { planned = target })).EnsureSuccessStatusCode();
        Assert.Empty(Of(await Tips(admin), "freeze"));
        Assert.Equal(1, _app.ScalarLong($"SELECT COUNT(*) FROM audit WHERE action='Einführung verschoben' AND detail LIKE 'Release #{rid}:%'"));
    }

    [Fact]
    public async Task Immer_dabei_ohne_Eintrag_und_doppelt()
    {
        var admin = _app.Admin();
        _app.Sql("INSERT INTO applications(name, customer, recurring) VALUES('E-Banking', 'Musterbank AG', 1)");
        var rid = await Flow.Release(admin, "Januar", Day(20));
        Assert.Contains("E-Banking", Of(await Tips(admin), "immer").Single().GetProperty("title").GetString());
        await Flow.Entry(admin, rid, new { category = "Neu", title = "E-Banking: keine Änderung" });
        Assert.Empty(Of(await Tips(admin), "immer"));
        await Flow.Entry(admin, rid, new { category = "Neu", title = "Login neu", reference = "4711" });
        await Flow.Entry(admin, rid, new { category = "Neu", title = "Login Fix", reference = "CHG 4711" });
        Assert.Contains("Change 4711", Of(await Tips(admin), "doppelt").Single().GetProperty("body").GetString());
    }

    [Fact]
    public async Task Offener_Incident_und_bald_live_mit_Luecken()
    {
        var admin = _app.Admin();
        var rid = await Flow.Release(admin, "Bald", Day(2));
        await Flow.Entry(admin, rid, new { category = "Fehlerbehebung", title = "Zahlungen", reference = "INC 20417" });
        _app.Sql("INSERT INTO heat_incidents(number, status, subject, fetched_at) VALUES('20417', 'Active', 'Zahlungen hängen', '2026-12-01')");
        var t = await Tips(admin);
        Assert.Contains("20417", Of(t, "incident").Single().GetProperty("title").GetString());
        var fehlt = Of(t, "fehlt").Single();
        Assert.True(fehlt.GetProperty("important").GetBoolean());
        Assert.StartsWith("#/eintrag/", fehlt.GetProperty("href").GetString());
        _app.Sql("UPDATE heat_incidents SET status='Resolved'");
        Assert.Empty(Of(await Tips(admin), "incident"));
    }

    [Fact]
    public async Task Ausblenden_und_Modus_nur_fuer_sich_selbst()
    {
        var admin = _app.Admin();
        (await admin.PostAsJsonAsync("/api/freezes", new { name = "Sperre", start = Day(1), end = Day(3) })).EnsureSuccessStatusCode();
        await Flow.Release(admin, "Gesperrt", Day(2));
        var author = _app.As("autorin", "Autor");
        Assert.NotEmpty(Of(await Tips(author), "freeze"));
        (await admin.PutAsJsonAsync("/api/tips/prefs", new { mute = "freeze", mode = "wichtig" })).EnsureSuccessStatusCode();
        var t = await Tips(admin);
        Assert.Empty(Of(t, "freeze"));
        Assert.Equal("wichtig", t.GetProperty("mode").GetString());
        Assert.Equal(["freeze"], t.GetProperty("muted").EnumerateArray().Select(x => x.GetString()));
        // Die andere Person sieht den Tipp weiter.
        Assert.NotEmpty(Of(await Tips(author), "freeze"));
        (await admin.PutAsJsonAsync("/api/tips/prefs", new { unmute = "freeze" })).EnsureSuccessStatusCode();
        Assert.NotEmpty(Of(await Tips(admin), "freeze"));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/tips/prefs", new { mode = "laut" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/tips/prefs", new { mute = "gibtsnicht" })).StatusCode);
    }

    [Fact]
    public async Task Leser_bekommen_keine_Tipps()
    {
        var admin = _app.Admin();
        (await admin.PostAsJsonAsync("/api/freezes", new { name = "Sperre", start = Day(1), end = Day(3) })).EnsureSuccessStatusCode();
        await Flow.Release(admin, "Gesperrt", Day(2));
        Assert.Empty((await Tips(_app.As("leser", "Leser"))).GetProperty("tips").EnumerateArray());
    }

    [Fact]
    public async Task Text_pruefen_Regeln_ohne_Assistent()
    {
        var admin = _app.Admin();
        var r = await admin.PostAsJsonAsync("/api/assist/check", new { text = "Admin hat srv-pay01 neu gestartet." });
        var issues = (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("issues").EnumerateArray().ToList();
        Assert.Contains(issues, i => i.GetProperty("text").GetString() == "Admin");
        Assert.Contains(issues, i => i.GetProperty("text").GetString() == "srv-pay01");
        // Mit KI, aber nicht eingerichtet: verständliche Meldung.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await admin.PostAsJsonAsync("/api/assist/check", new { text = "SAML", ai = true })).StatusCode);
    }

    [Fact]
    public async Task Hilfe_abgeschaltet_403_und_Einstellung_geprueft()
    {
        var admin = _app.Admin();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Assistant:Helpers"] = "text,hexerei" })).StatusCode);
        (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Assistant:Helpers"] = "check" })).EnsureSuccessStatusCode();
        var rid = await Flow.Release(admin, "Aus", Day(30));
        var eid = await Flow.Entry(admin, rid);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync($"/api/entries/{eid}/suggest", new { audience = "fach" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync("/api/assist/summary", new { releaseId = rid })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync("/api/assist/fields", new { title = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync("/api/assist/heat", new { releaseId = rid })).StatusCode);
        Assert.Equal(["check"], (await admin.GetFromJsonAsync<JsonElement>("/api/assistant")).GetProperty("helpers").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task KI_Hilfen_maskieren_und_Audit_ohne_Inhalt()
    {
        using var model = new FakeModel();
        var admin = _app.Admin();
        (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Assistant:Url"] = model.Url, ["Assistant:Model"] = "llama3.1" })).EnsureSuccessStatusCode();
        _app.As("amuster", "Autor");
        _app.Sql("UPDATE users SET display='Anna Muster' WHERE login='amuster'");

        // Text prüfen: Person maskiert, nur Funde aus dem gesendeten Text, keine Platzhalter als Fund.
        model.Answer = """{"issues":[{"text":"SAML","reason":"Fachbegriff","suggestion":"Anmeldung"},{"text":"Person 1","reason":"Name","suggestion":"Team"}]}""";
        var r = await admin.PostAsJsonAsync("/api/assist/check", new { entryId = 7, text = "Anna Muster stellt SAML um, Fragen an anna@bank.ch.", ai = true });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var issues = (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("issues").EnumerateArray().ToList();
        Assert.Contains(issues, i => i.GetProperty("text").GetString() == "SAML" && i.GetProperty("source").GetString() == "KI");
        Assert.Contains(issues, i => i.GetProperty("text").GetString() == "Anna Muster" && i.GetProperty("source").GetString() == "Regel");
        Assert.DoesNotContain(issues, i => i.GetProperty("text").GetString() == "Person 1");
        Assert.DoesNotContain("Anna", model.LastBody);
        Assert.DoesNotContain("anna@", model.LastBody);
        Assert.Contains("Person 1 stellt SAML um", model.LastBody);

        // Zusammenfassung: nur Fachtexte, maskiert; nichts gespeichert, Audit ohne Inhalt.
        var rid = await Flow.Release(admin, "Zusammenfassen", Day(30));
        await Flow.Entry(admin, rid, new { category = "Neu", title = "Zahlungen", textBusiness = "Anna Muster gibt neu zu zweit frei.", textTech = "Geheimes Detail XY" });
        model.Answer = "Zahlungen brauchen neu zwei Freigaben. Straße.";
        var dry = await (await admin.PostAsJsonAsync("/api/assist/summary", new { releaseId = rid, dryRun = true })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("Person 1 gibt neu zu zweit frei", dry.GetProperty("request").GetString());
        var before = model.LastBody;
        var sum = await (await admin.PostAsJsonAsync("/api/assist/summary", new { releaseId = rid })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Zahlungen brauchen neu zwei Freigaben. Strasse.", sum.GetProperty("text").GetString());
        Assert.NotEqual(before, model.LastBody);
        Assert.DoesNotContain("Geheimes Detail", model.LastBody);
        Assert.DoesNotContain("Anna", model.LastBody);

        // Felder: nur erlaubte Werte.
        model.Answer = """{"category":"Neu","impactLevel":"Mittel","downtime":"Keine","reason":"Neue Funktion"}""";
        var f = await (await admin.PostAsJsonAsync("/api/assist/fields", new { title = "Neue Freigabe", description = "Anna Muster" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Mittel", f.GetProperty("hint").GetProperty("impactLevel").GetString());

        // Heat: nur Changes ohne Release, nur gesendete Nummern zurück.
        _app.Sql("INSERT INTO heat_changes(number, status, subject, source, fetched_at) VALUES('4711','Approved','Firewall Zahlungen','Export','2026-12-01'),('4712','Approved','Drucker','Export','2026-12-01')");
        await Flow.Entry(admin, rid, new { category = "Neu", title = "Drucker", reference = "4712" });
        model.Answer = """{"changes":[{"number":"4711","reason":"Zahlungen"},{"number":"4712","reason":"schon verwendet"}]}""";
        var heat = await (await admin.PostAsJsonAsync("/api/assist/heat", new { releaseId = rid })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["4711"], heat.GetProperty("hints").EnumerateArray().Select(x => x.GetProperty("number").GetString()));
        Assert.DoesNotContain("Drucker", model.LastBody);

        var details = new List<string>();
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_app.DbPath};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT detail FROM audit WHERE action='Assistent genutzt'";
            using var rd = cmd.ExecuteReader();
            while (rd.Read()) details.Add(rd.GetString(0));
        }
        Assert.Equal(4, details.Count);
        Assert.All(details, d => { Assert.DoesNotContain("Anna", d); Assert.DoesNotContain("SAML", d); Assert.DoesNotContain("Zahlungen", d); Assert.Contains("Lokal", d); });
        Assert.Contains(details, d => d.StartsWith("Text prüfen, Eintrag 7:"));
        Assert.Contains(details, d => d.Contains("maskiert"));
    }
}
