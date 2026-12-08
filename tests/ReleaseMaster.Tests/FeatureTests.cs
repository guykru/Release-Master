using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

public sealed class DomainTests
{
    [Theory]
    [InlineData("Hoch", "Keine", "Getestet", "Mittel")]
    [InlineData("Hoch", "Über 30 Minuten", "Nicht möglich", "Hoch")]
    [InlineData("Gering", "Keine", "Getestet", "Niedrig")]
    [InlineData("Mittel", "Unter 30 Minuten", "Beschrieben, nicht getestet", "Mittel")]
    [InlineData("Hoch", "Unter 30 Minuten", "Beschrieben, nicht getestet", "Hoch")]
    [InlineData("Gering", "", "Getestet", "Offen")]
    [InlineData(null, null, null, "Offen")]
    public void Risikostufe_nach_Punkten(string? impact, string? downtime, string? rollback, string expected) =>
        Assert.Equal(expected, Risk.Level(impact, downtime, rollback));

    [Fact]
    public void Hoechstes_Risiko_eines_Release() => Assert.Equal("Hoch", Risk.Max(["Niedrig", "Offen", "Hoch", "Mittel"]));

    [Fact]
    public void Diff_erkennt_neu_geaendert_entfernt()
    {
        static SealedEntry E(string r, string t, string d) => new(r, "Neu", t, d, "", "", "", "", "", "", "", "", "Offen");
        var rows = ReleaseDiff.Compare([E("CHG-1", "A", "alt"), E("CHG-2", "B", "x"), E("", "C", "y")],
            [E("CHG-1", "A", "neu"), E("CHG-2", "B", "x"), E("CHG-3", "D", "z")]);
        Assert.Equal("Geändert", rows.Single(r => r.Reference == "CHG-1").Kind);
        Assert.Equal("Unverändert", rows.Single(r => r.Reference == "CHG-2").Kind);
        Assert.Equal("Neu", rows.Single(r => r.Reference == "CHG-3").Kind);
        Assert.Equal("Entfernt", rows.Single(r => r.Title == "C").Kind);
    }

    [Fact]
    public void Passwort_wird_geprueft()
    {
        var h = ReleaseMaster.Auth.Passwords.Hash("richtiges-passwort");
        Assert.True(ReleaseMaster.Auth.Passwords.Verify("richtiges-passwort", h));
        Assert.False(ReleaseMaster.Auth.Passwords.Verify("falsches-passwort", h));
        Assert.False(ReleaseMaster.Auth.Passwords.Verify("x", "kaputt"));
    }

    public static byte[] Docx(params (string Style, string Text)[] paragraphs)
    {
        var body = string.Concat(paragraphs.Select(p =>
            $"<w:p>{(p.Style.Length > 0 ? $"<w:pPr><w:pStyle w:val=\"{p.Style}\"/></w:pPr>" : "")}<w:r><w:t>{System.Security.SecurityElement.Escape(p.Text)}</w:t></w:r></w:p>"));
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            using var w = new StreamWriter(zip.CreateEntry("word/document.xml").Open());
            w.Write($"<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>{body}</w:body></w:document>");
        }
        return ms.ToArray();
    }

    [Fact]
    public void Word_Import_erkennt_Abschnitte_Kategorien_und_Tickets()
    {
        var file = Docx(("Heading1", "Sicherheit"), ("Heading2", "Abschaltung TLS 1.0 und 1.1 (CHG-10490)"), ("", "Alte Protokolle werden deaktiviert."),
            ("Heading1", "Verschiedenes"), ("Heading2", "Neues Logo"));
        var list = Importer.Read("notes.docx", new MemoryStream(file));
        Assert.Equal(2, list.Count);
        Assert.Equal("Sicherheit", list[0].Category);
        Assert.Equal("CHG-10490", list[0].Reference);
        Assert.Equal("Sicher", list[0].Level);
        Assert.Equal("Alte Protokolle werden deaktiviert.", list[0].Description);
        Assert.True(list[1].Confidence < list[0].Confidence);
    }

    [Fact]
    public void Csv_Import_ordnet_Spalten_ueber_Namen_zu()
    {
        var csv = "Ticket;Titel;Kategorie;Beschreibung\nCHG-1;Export v1 entfällt;Breaking Change;Bitte umstellen\n;Ohne alles;;\n";
        var list = Importer.Read("liste.csv", new MemoryStream(Encoding.UTF8.GetBytes(csv)));
        Assert.Equal(2, list.Count);
        Assert.Equal(("Breaking Change", "CHG-1", "Sicher"), (list[0].Category, list[0].Reference, list[0].Level));
        Assert.Equal("Unsicher", list[1].Level);
    }

    [Theory]
    [InlineData("kaputt.docx")]
    [InlineData("kaputt.xlsx")]
    [InlineData("bild.png")]
    public void Kaputte_oder_fremde_Datei_gibt_verstaendlichen_Fehler(string name) =>
        Assert.Throws<ImportException>(() => Importer.Read(name, new MemoryStream(Encoding.UTF8.GetBytes("kein zip"))));
}

public sealed class FeatureTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static async Task<long> Id(HttpResponseMessage r)
    {
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
    }

    private static object Complete(string title = "TLS 1.3") => new
    {
        category = "Sicherheit", title, description = "Alte Protokolle aus", reference = "CHG-10490", owner = "S. Brunner",
        testEvidence = "Protokoll Testumgebung", rollback = "Getestet", impactLevel = "Hoch", downtime = "Keine",
        textBusiness = "Sicherere Verbindungen.", textMgmt = "Sicherheit auf aktuellem Stand.",
    };

    [Theory]
    [InlineData("/api/releases")]
    [InlineData("/api/audit")]
    [InlineData("/api/users")]
    [InlineData("/api/settings")]
    [InlineData("/api/archive")]
    [InlineData("/api/auth/me")]
    public async Task Ohne_Anmeldung_gibt_es_401(string url)
    {
        app.Admin();
        var r = await app.CreateClient().GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
    }

    [Fact]
    public async Task Gesundheit_und_Status_sind_ohne_Anmeldung_erreichbar()
    {
        var http = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/health")).StatusCode);
        var s = await http.GetFromJsonAsync<JsonElement>("/api/auth/status");
        Assert.Equal("Local", s.GetProperty("mode").GetString());
    }

    [Fact]
    public async Task Ersteinrichtung_geht_nur_einmal()
    {
        app.Admin();
        var r = await app.CreateClient().PostAsJsonAsync("/api/setup", new { login = "zweiter", password = AppFactory.Password, code = "x" });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
    }

    [Fact]
    public async Task Falsches_Passwort_gibt_401_und_nach_5_Versuchen_429()
    {
        app.As("pechvogel", "Autor");
        var http = app.CreateClient();
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/api/auth/login", new { login = "pechvogel", password = "falsch" })).StatusCode);
        Assert.Equal((HttpStatusCode)429, (await http.PostAsJsonAsync("/api/auth/login", new { login = "pechvogel", password = AppFactory.Password })).StatusCode);
    }

    [Fact]
    public async Task Leser_darf_lesen_aber_nicht_schreiben()
    {
        var leser = app.As("leser1", "Leser");
        Assert.Equal(HttpStatusCode.OK, (await leser.GetAsync("/api/releases")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.PostAsJsonAsync("/api/releases", new { name = "X" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.GetAsync("/api/users")).StatusCode);
    }

    [Fact]
    public async Task Gesperrter_Benutzer_verliert_den_Zugang_sofort()
    {
        var weg = app.As("weg1", "Autor");
        Assert.Equal(HttpStatusCode.OK, (await weg.GetAsync("/api/releases")).StatusCode);
        app.Sql("UPDATE users SET active=0 WHERE login='weg1'");
        Assert.Equal(HttpStatusCode.Forbidden, (await weg.GetAsync("/api/releases")).StatusCode);
    }

    [Fact]
    public async Task Veraltete_Revision_gibt_409_und_ueberschreibt_nichts()
    {
        var a = app.As("autor-a", "Autor");
        var b = app.As("autor-b", "Autor");
        var rid = await Id(await a.PostAsJsonAsync("/api/releases", new { name = "Konflikt" }));
        var eid = await Id(await a.PostAsJsonAsync($"/api/releases/{rid}/entries", new { category = "Neu", title = "Start" }));
        Assert.Equal(HttpStatusCode.OK, (await a.PutAsJsonAsync($"/api/entries/{eid}", new { category = "Neu", title = "Von A", rev = 1 })).StatusCode);
        var r = await b.PutAsJsonAsync($"/api/entries/{eid}", new { category = "Neu", title = "Von B", rev = 1 });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Von A", body.GetProperty("current").GetProperty("title").GetString());
    }

    [Fact]
    public async Task Gesperrter_Eintrag_kann_von_anderen_nicht_gespeichert_werden()
    {
        var a = app.As("sperr-a", "Autor");
        var b = app.As("sperr-b", "Autor");
        var rid = await Id(await a.PostAsJsonAsync("/api/releases", new { name = "Sperre" }));
        var eid = await Id(await a.PostAsJsonAsync($"/api/releases/{rid}/entries", new { category = "Neu", title = "X" }));
        Assert.Equal(HttpStatusCode.OK, (await a.PostAsync($"/api/entries/{eid}/lock", null)).StatusCode);
        Assert.Equal((HttpStatusCode)423, (await b.PutAsJsonAsync($"/api/entries/{eid}", new { category = "Neu", title = "Y", rev = 1 })).StatusCode);
        await a.PostAsync($"/api/entries/{eid}/unlock", null);
        Assert.Equal(HttpStatusCode.OK, (await b.PutAsJsonAsync($"/api/entries/{eid}", new { category = "Neu", title = "Y", rev = 1 })).StatusCode);
    }

    [Fact]
    public async Task Board_Ablauf_mit_Vier_Augen_und_Siegel()
    {
        var autor = app.As("ablauf-autor", "Autor");
        var pruefer = app.As("ablauf-pruefer", "Prüfer");
        var freigeber = app.As("ablauf-freigeber", "Freigeber");
        var rid = await Id(await autor.PostAsJsonAsync("/api/releases", new { name = "Kernbank 2026.12", customer = "Musterbank AG", planned = "2026-12-19" }));
        var eid = await Id(await autor.PostAsJsonAsync($"/api/releases/{rid}/entries", new { category = "Neu", title = "Unvollständig" }));

        Assert.Equal(HttpStatusCode.OK, (await autor.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" })).StatusCode);
        // Autor darf nicht freigeben; unvollständig geht auch für den Prüfer nicht.
        Assert.Equal(HttpStatusCode.Forbidden, (await autor.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await pruefer.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben" })).StatusCode);

        var entry = await autor.GetFromJsonAsync<JsonElement>($"/api/entries/{eid}");
        Assert.Equal(4, entry.GetProperty("gaps").GetArrayLength());
        var put = await autor.PutAsJsonAsync($"/api/entries/{eid}", Merge(Complete("Vollständig"), entry.GetProperty("rev").GetInt64()));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        entry = await autor.GetFromJsonAsync<JsonElement>($"/api/entries/{eid}");
        Assert.Equal(0, entry.GetProperty("gaps").GetArrayLength());
        Assert.Equal("Mittel", entry.GetProperty("risk").GetString());

        Assert.Equal(HttpStatusCode.OK, (await pruefer.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben" })).StatusCode);
        // Ein Prüfer ist kein Freigeber.
        Assert.Equal(HttpStatusCode.Forbidden, (await pruefer.PostAsync($"/api/releases/{rid}/approve", null)).StatusCode);
        var ok = await freigeber.PostAsync($"/api/releases/{rid}/approve", null);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var seal = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("v1.0", seal.GetProperty("version").GetString());

        var sid = seal.GetProperty("id").GetInt64();
        var v = await freigeber.GetFromJsonAsync<JsonElement>($"/api/archive/{sid}/verify");
        Assert.True(v.GetProperty("ok").GetBoolean());
        var html = await freigeber.GetStringAsync($"/api/archive/{sid}/html");
        Assert.Contains("Vollständig", html);
        var pdf = await freigeber.GetAsync($"/api/archive/{sid}/pdf");
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        var bytes = await pdf.Content.ReadAsByteArrayAsync();
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));
        Assert.Contains("pdfaid:part", Encoding.Latin1.GetString(bytes)); // PDF/A-Kennung in den Metadaten

        // Danach: Änderung öffnet das Release wieder, Diff zeigt sie gegenüber der versiegelten Fassung.
        entry = await autor.GetFromJsonAsync<JsonElement>($"/api/entries/{eid}");
        await autor.PutAsJsonAsync($"/api/entries/{eid}", Merge(Complete("Vollständig geändert"), entry.GetProperty("rev").GetInt64()));
        var rel = await autor.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}");
        Assert.Equal("Entwurf", rel.GetProperty("release").GetProperty("status").GetString());
        var diff = await autor.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/diff?base=sealed");
        Assert.Equal("Geändert", diff.GetProperty("rows")[0].GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Wer_mitgeschrieben_hat_kann_nicht_freigeben_auch_nicht_als_Administrator()
    {
        var chef = app.As("chef", "Autor", "Prüfer", "Freigeber", "Administrator");
        var pruefer = app.As("selbst-pruefer", "Prüfer");
        var rid = await Id(await chef.PostAsJsonAsync("/api/releases", new { name = "Selbst" }));
        var eid = await Id(await chef.PostAsJsonAsync($"/api/releases/{rid}/entries", Complete()));
        await chef.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" });
        Assert.Equal(HttpStatusCode.OK, (await pruefer.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben" })).StatusCode);
        var r = await chef.PostAsync($"/api/releases/{rid}/approve", null);
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
    }

    [Fact]
    public async Task Manipulierte_versiegelte_Fassung_wird_erkannt()
    {
        var autor = app.As("siegel-autor", "Autor");
        var pruefer = app.As("siegel-pruefer", "Prüfer", "Freigeber");
        var rid = await Id(await autor.PostAsJsonAsync("/api/releases", new { name = "Siegel", planned = "2026-12-19" }));
        var eid = await Id(await autor.PostAsJsonAsync($"/api/releases/{rid}/entries", Complete()));
        await autor.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" });
        await pruefer.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben" });
        var sid = await Id(await pruefer.PostAsync($"/api/releases/{rid}/approve", null));

        Assert.ThrowsAny<Exception>(() => app.Sql($"UPDATE seals SET content='x' WHERE id={sid}"));
        app.Sql($"DROP TRIGGER IF EXISTS seals_no_update; UPDATE seals SET content=replace(content, 'TLS', 'SSL') WHERE id={sid}");
        var v = await pruefer.GetFromJsonAsync<JsonElement>($"/api/archive/{sid}/verify");
        Assert.False(v.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Kommentare_werden_gespeichert_und_gezaehlt()
    {
        var a = app.As("kommentar-a", "Autor");
        var leser = app.As("kommentar-leser", "Leser");
        var rid = await Id(await a.PostAsJsonAsync("/api/releases", new { name = "Kommentare" }));
        var eid = await Id(await a.PostAsJsonAsync($"/api/releases/{rid}/entries", new { category = "Neu", title = "X" }));
        Assert.Equal(HttpStatusCode.OK, (await leser.PostAsJsonAsync($"/api/entries/{eid}/comments", new { text = "@kommentar-a bitte prüfen" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await leser.PostAsJsonAsync($"/api/entries/{eid}/comments", new { text = "  " })).StatusCode);
        var list = await a.GetFromJsonAsync<JsonElement>($"/api/entries/{eid}/comments");
        Assert.Equal("kommentar-leser", list[0].GetProperty("user").GetString());
        var rel = await a.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}");
        Assert.Equal(1, rel.GetProperty("entries")[0].GetProperty("comments").GetInt64());
    }

    [Fact]
    public async Task Import_liefert_Vorschau_und_lehnt_kaputte_Dateien_ab()
    {
        var a = app.As("import-a", "Autor");
        var ok = await a.PostAsync("/api/import?name=notes.docx", new ByteArrayContent(DomainTests.Docx(("Heading1", "Fehlerbehebung"), ("Heading2", "Valuta korrigiert"), ("", "Text"))));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var list = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Fehlerbehebung", list[0].GetProperty("category").GetString());
        var bad = await a.PostAsync("/api/import?name=x.docx", new ByteArrayContent(Encoding.UTF8.GetBytes("nicht zip")));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task Ohne_zweiten_Administrator_gilt_die_Rolle_sofort()
    {
        using var solo = new AppFactory();
        var admin = solo.Admin();
        await Id(await admin.PostAsJsonAsync("/api/users", new { login = "zweite", roles = new[] { "Administrator" }, password = AppFactory.Password }));
        var u = (await admin.GetFromJsonAsync<JsonElement>("/api/users")).EnumerateArray().Single(x => x.GetProperty("login").GetString() == "zweite");
        Assert.Contains("Administrator", u.GetProperty("roles").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task Neue_Administratorrolle_braucht_eine_zweite_Person()
    {
        var admin = app.Admin();
        app.As("weiterer-admin", "Administrator");
        var uid = await Id(await admin.PostAsJsonAsync("/api/users", new { login = "neu-admin", roles = new[] { "Autor", "Administrator" }, password = AppFactory.Password }));
        var users = await admin.GetFromJsonAsync<JsonElement>("/api/users");
        var u = users.EnumerateArray().Single(x => x.GetProperty("login").GetString() == "neu-admin");
        Assert.Equal("Administrator", u.GetProperty("pendingRoles")[0].GetString());
        Assert.DoesNotContain("Administrator", u.GetProperty("roles").EnumerateArray().Select(x => x.GetString()));
        // Wer beantragt hat, kann nicht selbst bestätigen.
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsync($"/api/users/{uid}/confirm", null)).StatusCode);
        var zweiter = app.As("zweiter-admin", "Administrator");
        Assert.Equal(HttpStatusCode.OK, (await zweiter.PostAsync($"/api/users/{uid}/confirm", null)).StatusCode);
    }

    [Fact]
    public async Task Letzter_Administrator_kann_nicht_entfernt_werden()
    {
        using var solo = new AppFactory();
        var admin = solo.Admin();
        var users = await admin.GetFromJsonAsync<JsonElement>("/api/users");
        var id = users[0].GetProperty("id").GetInt64();
        var r = await admin.PutAsJsonAsync($"/api/users/{id}", new { roles = new[] { "Autor" } });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
    }

    [Fact]
    public async Task Einstellungen_speichern_und_unbekannte_ablehnen()
    {
        var admin = app.Admin();
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Assistant:Url"] = "https://llm.example" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Boese"] = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Auth:Mode"] = "Quatsch" })).StatusCode);
        var list = await admin.GetFromJsonAsync<JsonElement>("/api/settings");
        Assert.Equal("https://llm.example", list.EnumerateArray().Single(x => x.GetProperty("key").GetString() == "Assistant:Url").GetProperty("value").GetString());
        var autor = app.As("kein-admin", "Autor");
        Assert.Equal(HttpStatusCode.Forbidden, (await autor.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Assistant:Url"] = "x" })).StatusCode);
    }

    private static Dictionary<string, object?> Merge(object o, long rev)
    {
        var d = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(o))!;
        d["rev"] = rev;
        return d;
    }
}
