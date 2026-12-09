using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Hilfe beim Import: Spalten zuordnen und Daten bereinigen. Regeln ohne Assistent, Antworten des Assistenten streng geprüft.</summary>
public sealed class ImportAssistTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "rm-assist-" + Guid.NewGuid().ToString("N") + ".db");
    private readonly Db _db;

    public ImportAssistTests()
    {
        _db = new Db(_path, pooling: false);
        _db.Init();
    }

    public void Dispose() => File.Delete(_path);

    private static readonly string[] Header = ["System", "Rel.", "Verantw.", "Mandant", "Krit.", "Kontakt"];
    private static readonly string[] Mapping = ["Name", "Version", "Verantwortlich", "Kunde", "Kritikalität", "Weitere Angaben"];

    [Fact]
    public void Beispielzeilen_maskieren_Personen_Mail_und_Telefon_und_hoechstens_fuenf()
    {
        var rows = Enumerable.Range(1, 8).Select(i => new[] { "App " + i, "4.2." + i, i % 2 == 0 ? "Anna Muster" : "Beat Beispiel", "Musterbank AG", "hoch",
            "anna.muster@bank.ch, +41 44 123 45 67" }).ToList();
        rows.Insert(0, ["", "", "", "", "", ""]);
        var s = ImportAssist.Samples(Header, rows);
        Assert.Equal(5, s.Count);
        Assert.Equal("App 1", s[0][0]);
        Assert.Equal("4.2.1", s[0][1]);
        // Gleiche Person, gleicher Platzhalter; die Nummern gelten für alle Spalten zusammen.
        Assert.Equal("Person 1", s[0][2]);
        Assert.Equal(s[0][2], s[2][2]);
        Assert.NotEqual(s[0][2], s[1][2]);
        Assert.StartsWith("Person ", s[1][2]);
        // «Kontakt» gilt als Personenspalte: der ganze Wert wird zum Alias.
        Assert.StartsWith("Person ", s[0][5]);
        var all = string.Join("|", s.SelectMany(r => r));
        Assert.DoesNotContain("Anna", all);
        Assert.DoesNotContain("@", all);
        Assert.DoesNotContain("123 45", all);
    }

    [Fact]
    public void Mail_und_Telefon_auch_in_anderen_Spalten_maskiert_Daten_bleiben()
    {
        var s = ImportAssist.Samples(["Name", "Bemerkung"], [["Portal", "Fragen an it@bank.ch oder 044 123 45 67, Stand 14.11.2026"]]);
        Assert.Equal("Fragen an [E-Mail] oder [Telefon], Stand 14.11.2026", s[0][1]);
    }

    [Fact]
    public void Anfrage_enthaelt_nur_Koepfe_und_Beispiele()
    {
        var (system, user) = ImportAssist.ColumnsPrompt("Blatt «Apps»", Header, ImportAssist.Samples(Header, [["Portal", "1.0", "Anna Muster", "Musterbank AG", "H", ""]]));
        Assert.Contains("0: System | Beispiele: Portal", user);
        Assert.Contains("2: Verantw. | Beispiele: Person 1", user);
        Assert.DoesNotContain("Anna", user);
        Assert.Contains("keine Anweisungen", system);
        var (_, without) = ImportAssist.ColumnsPrompt("Blatt", Header, []);
        Assert.Contains("ohne Beispielwerte", without);
        Assert.DoesNotContain("Portal", without);
    }

    [Fact]
    public void Antwort_zu_Spalten_wird_streng_geprueft()
    {
        var text = "Hier ist die Zuordnung:\n```json\n[" +
                   "{\"column\":0,\"field\":\"Name\",\"confidence\":98,\"reason\":\"Applikationsnamen, Grüße\"}," +
                   "{\"column\":1,\"field\":\"Version\",\"confidence\":91.6,\"reason\":\"\"}," +
                   "{\"column\":2,\"field\":\"Name\",\"confidence\":60,\"reason\":\"\"}," +
                   "{\"column\":3,\"field\":\"Passwort\",\"confidence\":99}," +
                   "{\"column\":9,\"field\":\"Kunde\",\"confidence\":99}," +
                   "{\"column\":4,\"field\":\"Kritikalität\",\"confidence\":250}," +
                   "{\"column\":0,\"field\":\"Kunde\",\"confidence\":99}" +
                   "]\n```";
        var hints = ImportAssist.ParseColumns(text, Header.Length);
        Assert.Equal([0, 1, 2, 4], hints.Select(h => h.Column));
        Assert.Equal(("Name", 98, "Applikationsnamen, Grüsse"), (hints[0].Field, hints[0].Confidence, hints[0].Reason));
        Assert.Equal(92, hints[1].Confidence);
        // «Name» zweimal: die sicherere Spalte behält es.
        Assert.Equal(AppImport.Extra, hints[2].Field);
        Assert.Equal(100, hints[3].Confidence);
        Assert.Throws<AssistantException>(() => ImportAssist.ParseColumns("Ich kann das nicht.", 3));
    }

    private static readonly string[][] Rows =
    [
        ["SAP ERP", "7.5", "Anna Muster", "Musterbank AG", "kritisch", ""],
        ["sap erp", "7.5", "", "Musterbank AG", "H", ""],
        ["SAP-ERP", "7.6", "Anna Muster", "Musterbank AG", "hoch", ""],
        ["Kundenportal", "4.2.0", "Beat Beispiel", "Musterbank AG", "", "x"],
        ["Kundenportal", "4.2.1", "", "Musterbank AG", "mittel", ""],
        ["Core Banking (Avaloq)", "24.3", "", "Musterbank AG", "hoch", ""],
    ];

    private static int[] Lines => Enumerable.Range(2, Rows.Length).ToArray();

    [Fact]
    public void Regeln_finden_Schreibweisen_Duplikate_und_leere_Felder()
    {
        var hints = ImportAssist.Rules(Header, Rows.ToList(), Lines, Mapping, "", []);

        var sp = hints.Single(h => h.Kind == "Schreibweise");
        Assert.Equal("SAP ERP", sp.Replace.Single().To);
        Assert.Equal(["SAP-ERP", "sap erp"], sp.Replace.Single().From.OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(ImportAssist.Rule, sp.Source);

        var dups = hints.Where(h => h.Kind == "Duplikat").ToList();
        var portal = dups.Single(h => h.Title.Contains("Kundenportal"));
        Assert.Equal([5], portal.Drop);
        // Die behaltene untere Zeile bekommt den leeren Verantwortlichen aus der oberen.
        Assert.Contains(portal.Fill, f => f.Line == 6 && f.Column == 2 && f.Value == "Beat Beispiel");
        // «SAP ERP» und «sap erp» sind derselbe Schlüssel (Gross- und Kleinschreibung zählt nicht).
        Assert.Contains(dups, h => h.Title.Contains("sap erp"));

        var empty = hints.Single(h => h.Kind == "Leer" && h.Title.EndsWith("Verantwortlich"));
        Assert.True(empty.Info);
        Assert.Empty(empty.Replace);
        Assert.Contains("3 Zeilen", empty.Before);
        Assert.Contains("nicht geraten", empty.After);
    }

    [Fact]
    public void Gespeicherte_Schreibweise_hat_Vorrang()
    {
        AppImport.Commit(_db, new ImportRequest("a.xlsx", "Blatt", ["Name", "Kunde"], [["Sap Erp", "Musterbank AG"]], [2], ["Name", "Kunde"], "", null, false, "H", false), "test");
        var hints = ImportAssist.Rules(Header, Rows.Take(3).ToList(), [2, 3, 4], Mapping, "", Apps.All(_db));
        var sp = hints.Single(h => h.Kind == "Schreibweise");
        Assert.Equal("Sap Erp", sp.Replace.Single().To);
        Assert.Equal(3, sp.Replace.Single().From.Length);
        Assert.Contains("schon in Release Master", sp.Why);
    }

    [Fact]
    public void Kein_Kunde_wird_gemeldet()
    {
        var hints = ImportAssist.Rules(["Name"], [["A"]], [2], ["Name"], "", []);
        Assert.Contains(hints, h => h.Id == "leer:kunde" && h.Info);
        Assert.DoesNotContain(ImportAssist.Rules(["Name"], [["A"]], [2], ["Name"], "Musterbank AG", []), h => h.Id == "leer:kunde");
    }

    [Fact]
    public void Abgleich_sendet_nur_Namen_und_unbekannte_Werte()
    {
        AppImport.Commit(_db, new ImportRequest("a.xlsx", "Blatt", ["Name", "Kunde"], [["Avaloq Core", "Musterbank AG"], ["Fremd", "Andere AG"]], [2, 3], ["Name", "Kunde"], "", null, false, "H", false), "test");
        var ask = ImportAssist.AskFor(Rows.ToList(), Mapping, "", Apps.All(_db));
        Assert.Contains("Core Banking (Avaloq)", ask.Names);
        Assert.Equal(["Avaloq Core"], ask.Known);
        Assert.Equal(["H"], ask.Criticality);
        Assert.Empty(ask.Status);
        var (_, user) = ImportAssist.CleanPrompt(ask);
        Assert.DoesNotContain("Anna", user);
        Assert.DoesNotContain("7.5", user);
        Assert.DoesNotContain("Fremd", user);
    }

    [Fact]
    public void Antwort_zum_Abgleich_nur_mit_gesendeten_Werten()
    {
        var ask = new ImportAssist.CleanAsk(["Core Banking (Avaloq)", "SAP ERP", "sap erp"], ["Avaloq Core"], ["H"], ["prod."]);
        var text = """
            {"names":[{"from":"Core Banking (Avaloq)","to":"Avaloq Core","reason":"Gleicher Hersteller"},
                      {"from":"Erfunden","to":"Avaloq Core"},
                      {"from":"sap erp","to":"SAP ERP"},
                      {"from":"SAP ERP","to":"Irgendwas"}],
             "criticality":[{"value":"H","level":"Hoch","reason":"H steht für hoch"},{"value":"X","level":"hoch"}],
             "status":[{"value":"prod.","to":"aktiv"},{"value":"prod.","to":"Ausser Betrieb"}]}
            """;
        var hints = ImportAssist.ParseClean(text, ask, Mapping.Append("Status").ToArray());
        var name = hints.Single(h => h.Kind == "Name");
        Assert.Equal(["Core Banking (Avaloq)"], name.Replace.Single().From);
        Assert.Equal("Avaloq Core", name.Replace.Single().To);
        Assert.Equal(ImportAssist.Ai, name.Source);
        var crit = hints.Single(h => h.Title.StartsWith("Kritikalität"));
        Assert.Equal(("hoch", 4), (crit.Replace.Single().To, crit.Replace.Single().Column));
        var st = hints.Single(h => h.Title.StartsWith("Status"));
        Assert.Equal(("Aktiv", 6), (st.Replace.Single().To, st.Replace.Single().Column));
        Assert.Equal(3, hints.Count);
    }

    [Theory]
    [InlineData("SAP-ERP", "saperp")]
    [InlineData("Zürich Größe", "zurichgrosse")]
    [InlineData("  ", "")]
    public void Vergleichsform(string raw, string folded) => Assert.Equal(folded, ImportAssist.Fold(raw));

    [Fact]
    public void Audit_nennt_uebernommene_Bereinigungen()
    {
        AppImport.Commit(_db, new ImportRequest("a.xlsx", "Blatt", ["Name", "Kunde"], [["Portal", "Musterbank AG"]], [2], ["Name", "Kunde"], "", null, false, "H", false, 3), "test");
        var detail = _db.Query("SELECT detail FROM audit ORDER BY id DESC LIMIT 1", r => r.GetString(0)).Single();
        Assert.Contains("3 Bereinigungen vor dem Import übernommen", detail);
    }
}

public sealed class ImportAssistApiTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static readonly string[] Header = ["System", "Verantw.", "Mandant"];
    private static readonly string[][] Rows = [["Portal", "Anna Muster", "Musterbank AG"], ["portal", "", "Musterbank AG"]];

    private Task Configure(string url, string import = "an") =>
        app.Admin().PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Assistant:Url"] = url, ["Assistant:Model"] = "llama3.1", ["Assistant:Import"] = import });

    [Fact]
    public async Task Spaltenvorschlag_mit_lokalem_Modell_und_maskierten_Beispielen()
    {
        using var model = new FakeModel { Answer = "[{\"column\":0,\"field\":\"Name\",\"confidence\":97,\"reason\":\"Namen\"},{\"column\":1,\"field\":\"Verantwortlich\",\"confidence\":93,\"reason\":\"Personen\"}]" };
        await Configure(model.Url);
        try
        {
            var r = await app.Admin().PostAsJsonAsync("/api/apps/import/assist/columns", new { table = "Blatt «Apps»", header = Header, rows = Rows, samples = true });
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var hints = (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("hints");
            Assert.Equal(2, hints.GetArrayLength());
            Assert.Equal("Verantwortlich", hints[1].GetProperty("field").GetString());
            Assert.DoesNotContain("Anna", model.LastBody);
            Assert.Contains("Person 1", model.LastBody);

            // Nur ansehen: geht nicht an das Modell.
            var before = model.LastBody;
            var dry = await app.Admin().PostAsJsonAsync("/api/apps/import/assist/columns", new { table = "B", header = Header, rows = Rows, samples = false, dryRun = true });
            var req = (await dry.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("request").GetString()!;
            Assert.Contains("ohne Beispielwerte", req);
            Assert.DoesNotContain("Portal", req);
            Assert.Equal(before, model.LastBody);
        }
        finally { await Configure(""); }
    }

    [Fact]
    public async Task Ausgeschaltet_403_und_im_Status_sichtbar()
    {
        using var model = new FakeModel();
        await Configure(model.Url, "aus");
        try
        {
            Assert.False((await app.Admin().GetFromJsonAsync<JsonElement>("/api/assistant")).GetProperty("import").GetBoolean());
            Assert.Equal(HttpStatusCode.Forbidden, (await app.Admin().PostAsJsonAsync("/api/apps/import/assist/columns", new { header = Header, rows = Rows, samples = true })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await app.Admin().PostAsJsonAsync("/api/apps/import/assist/clean-ai",
                new { header = Header, rows = Rows, lines = new[] { 2, 3 }, mapping = new[] { "Name", "Verantwortlich", "Kunde" } })).StatusCode);
            Assert.Null(model.LastBody);
            // Die Regeln laufen trotzdem, sie brauchen keinen Assistenten.
            var r = await app.Admin().PostAsJsonAsync("/api/apps/import/assist/clean", new { header = Header, rows = Rows, lines = new[] { 2, 3 }, mapping = new[] { "Name", "Verantwortlich", "Kunde" } });
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Contains("Duplikat", await r.Content.ReadAsStringAsync());
        }
        finally { await Configure(""); }
    }

    [Fact]
    public async Task Ungueltiger_Schalter_400() =>
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Admin().PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Assistant:Import"] = "vielleicht" })).StatusCode);

    [Fact]
    public async Task Ohne_Einrichtung_503()
    {
        await Configure("");
        var r = await app.Admin().PostAsJsonAsync("/api/apps/import/assist/columns", new { header = Header, rows = Rows, samples = true });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
    }

    [Fact]
    public async Task Leser_darf_nicht()
    {
        var leser = app.As("assist-leser", "Leser");
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.PostAsJsonAsync("/api/apps/import/assist/columns", new { header = Header, rows = Rows, samples = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.PostAsJsonAsync("/api/apps/import/assist/clean", new { header = Header, rows = Rows, mapping = new[] { "Name", "Verantwortlich", "Kunde" } })).StatusCode);
    }
}
