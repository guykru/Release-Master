using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>KI für das ganze Release: Release Notes für drei Leser, fehlende Fachtexte, «Frag das Release».</summary>
public sealed class AiReleaseTests : IDisposable
{
    private readonly AppFactory _app = new();
    private readonly FakeModel _model = new();
    public void Dispose() { _model.Dispose(); _app.Dispose(); }
    private Db Db => _app.Services.GetRequiredService<Db>();

    private async Task<(HttpClient Admin, long Rid)> Setup()
    {
        var admin = _app.Admin();
        (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Assistant:Url"] = _model.Url, ["Assistant:Model"] = "llama3.1" })).EnsureSuccessStatusCode();
        _app.As("amuster", "Autor");
        _app.Sql("UPDATE users SET display='Anna Muster' WHERE login='amuster'");
        var rid = await Flow.Release(admin, "Patchday Januar", "2027-01-21", "Musterbank AG");
        return (admin, rid);
    }

    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        if (!r.IsSuccessStatusCode) throw new Exception($"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Release_Notes_fuer_Kunden_pruefen_Unterbruch_und_Namen()
    {
        var (admin, rid) = await Setup();
        await Flow.Entry(admin, rid, new { category = "Neu", title = "E-Banking Update", description = "Anna Muster spielt das Update ein.", impact = "E-Banking",
            reference = "CHG 1", impactLevel = "Mittel", downtime = "Über 30 Minuten", textBusiness = "Neue Ansicht im E-Banking." });

        var dry = await Ok(await admin.PostAsJsonAsync("/api/assist/notes", new { releaseId = rid, audience = "kunde", dryRun = true }));
        var request = dry.GetProperty("request").GetString()!;
        Assert.DoesNotContain("Anna Muster", request);
        Assert.Contains("Über 30 Minuten", request);

        _model.Answer = """{"head":"Neues E-Banking ab 21. Januar","points":["Das E-Banking bekommt eine neue Ansicht.","Person 1 informiert Sie.","Fragen an CHG-4711 richten."]}""";
        var d = await Ok(await admin.PostAsJsonAsync("/api/assist/notes", new { releaseId = rid, audience = "kunde" }));
        var points = d.GetProperty("points").EnumerateArray().Select(p => p.GetString()).ToList();
        Assert.DoesNotContain(points, p => p!.Contains("Person 1"));
        var checks = d.GetProperty("checks").EnumerateArray().ToList();
        Assert.Contains(checks, c => !c.GetProperty("ok").GetBoolean() && c.GetProperty("text").GetString()!.Contains("Unterbruch nicht erwähnt"));
        Assert.Contains(checks, c => !c.GetProperty("ok").GetBoolean() && c.GetProperty("text").GetString()!.Contains("CHG-4711"));

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/assist/notes", new { releaseId = rid, audience = "alle" })).StatusCode);
        var audit = await admin.GetStringAsync("/api/audit");
        Assert.Contains("Release Notes «Kunde und Fachbereich»", audit);
        Assert.DoesNotContain("neue Ansicht", audit);
    }

    [Fact]
    public async Task Fehlende_Fachtexte_nur_fuer_leere_Felder_und_nur_gefragte_Eintraege()
    {
        var (admin, rid) = await Setup();
        var a = await Flow.Entry(admin, rid, new { category = "Neu", title = "Firewall", description = "Regel neu", impact = "Firewall", reference = "CHG 1", impactLevel = "Hoch", downtime = "Keine", rollback = "Getestet" });
        var b = await Flow.Entry(admin, rid, Flow.Complete("Fertig", "Niedrig"));
        _model.Answer = $$"""{"texts":[{"id":{{a}},"business":"Sicherere Verbindungen für alle.","mgmt":"Weniger Angriffsfläche."},{"id":{{b}},"business":"Darf nicht ersetzen."},{"id":999,"business":"Fremd"}]}""";
        var r = await Ok(await admin.PostAsJsonAsync("/api/assist/texts", new { releaseId = rid }));
        var drafts = r.GetProperty("drafts").EnumerateArray().ToList();
        var d = Assert.Single(drafts);
        Assert.Equal(a, d.GetProperty("entryId").GetInt64());
        Assert.Equal("Weniger Angriffsfläche.", d.GetProperty("mgmt").GetString());

        (await admin.PostAsJsonAsync($"/api/entries/{a}/texts", new { business = d.GetProperty("business").GetString(), mgmt = d.GetProperty("mgmt").GetString() })).EnsureSuccessStatusCode();
        var row = Db.Query("SELECT text_business, text_mgmt FROM entries WHERE id=$a", x => (x.GetString(0), x.GetString(1)), a).Single();
        Assert.Equal(("Sicherere Verbindungen für alle.", "Weniger Angriffsfläche."), row);
        // Bestehende Texte bleiben.
        var again = await Ok(await admin.PostAsJsonAsync($"/api/entries/{b}/texts", new { business = "Ersetzt?" }));
        Assert.False(again.GetProperty("filled").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.As("leser", "Leser").PostAsJsonAsync($"/api/entries/{a}/texts", new { business = "x" })).StatusCode);
    }

    [Fact]
    public async Task Frag_das_Release_maskiert_setzt_Namen_wieder_ein_und_prueft_Aktionen()
    {
        var (admin, rid) = await Setup();
        var eid = await Flow.Entry(admin, rid, new { category = "Neu", title = "Zahlungsverkehr 6.4", description = "Update", impact = "Zahlungsverkehr", reference = "CHG 2", owner = "Anna Muster" });

        var dry = await Ok(await admin.PostAsJsonAsync("/api/assist/ask", new { releaseId = rid, question = "Was macht Anna Muster?", dryRun = true }));
        var request = dry.GetProperty("request").GetString()!;
        Assert.DoesNotContain("Anna Muster", request);
        Assert.Contains($"E{eid}", request);
        Assert.Contains("Bis Go fehlt noch", request);

        _model.Answer = $$$"""{"answer":"Person 1 ist verantwortlich für E{{{eid}}}.","sources":["E{{{eid}}}"],"action":{"type":"special-test","entry":{{{eid}}},"hint":"SIC testen"}}""";
        var r = await Ok(await admin.PostAsJsonAsync("/api/assist/ask", new { releaseId = rid, question = "Wer macht das?" }));
        Assert.Contains("Anna Muster", r.GetProperty("answer").GetString());
        var call = r.GetProperty("action").GetProperty("calls").EnumerateArray().Single();
        Assert.Equal($"/api/entries/{eid}/special-test", call.GetProperty("url").GetString());
        // Erst der Klick führt die Aktion aus.
        Assert.Equal(0, Db.Query("SELECT special_test FROM entries WHERE id=$a", x => x.GetInt64(0), eid).Single());

        // Fremde Einträge, ungültige Daten und Aktionen ohne Recht werden verworfen.
        _model.Answer = """{"answer":"Ja.","sources":[],"action":{"type":"special-test","entry":99999}}""";
        Assert.Equal(JsonValueKind.Null, (await Ok(await admin.PostAsJsonAsync("/api/assist/ask", new { releaseId = rid, question = "x" }))).GetProperty("action").ValueKind);
        _model.Answer = """{"answer":"Ja.","sources":[],"action":{"type":"move","date":"2020-01-01"}}""";
        Assert.Equal(JsonValueKind.Null, (await Ok(await admin.PostAsJsonAsync("/api/assist/ask", new { releaseId = rid, question = "x" }))).GetProperty("action").ValueKind);
        _model.Answer = """{"answer":"Ja.","sources":[],"action":{"type":"move","date":"2027-02-04"}}""";
        var reviewer = _app.As("pruefer", "Prüfer");
        Assert.Equal(JsonValueKind.Null, (await Ok(await reviewer.PostAsJsonAsync("/api/assist/ask", new { releaseId = rid, question = "x" }))).GetProperty("action").ValueKind);
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.As("leser", "Leser").PostAsJsonAsync("/api/assist/ask", new { releaseId = rid, question = "x" })).StatusCode);

        var audit = await admin.GetStringAsync("/api/audit");
        Assert.Contains($"Frage an Release #{rid}", audit);
        Assert.DoesNotContain("Wer macht das", audit);
    }

    [Fact]
    public async Task Hilfen_lassen_sich_einzeln_abschalten()
    {
        var (admin, rid) = await Setup();
        (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { [AiHelp.SettingKey] = "text" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync("/api/assist/ask", new { releaseId = rid, question = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync("/api/assist/notes", new { releaseId = rid, audience = "it" })).StatusCode);
    }

    [Fact]
    public void Masker_setzt_nur_eigene_Platzhalter_zurueck()
    {
        var m = new AiHelp.Masker(["Anna Muster", "Beat Frei"]);
        var masked = m.Mask("Anna Muster und Beat Frei");
        Assert.Equal("Person 1 und Person 2", masked);
        Assert.Equal("Anna Muster fragt Person 3", m.Unmask("Person 1 fragt Person 3"));
    }

    [Fact]
    public async Task Frag_das_Release_sendet_keine_Testnachweise_und_verwirft_kaputte_Antworten()
    {
        var (admin, rid) = await Setup();
        HeatStore.Save(Db, [new HeatChange("71001", "Approved", "Firewall-Regel", new Dictionary<string, string> { ["Owner"] = "M. Keller", ["Test Plan"] = "Geheimer Testplan INT" })],
            "Export", "test", "1 Change");
        await Flow.Entry(admin, rid, new { category = "Neu", title = "Firewall", description = "Regel", impact = "Firewall", reference = "CHG 71001" });
        var dry = await Ok(await admin.PostAsJsonAsync("/api/assist/ask", new { releaseId = rid, question = "Was fehlt?", dryRun = true }));
        var request = dry.GetProperty("request").GetString()!;
        Assert.Contains("Testnachweis fehlt", request);
        Assert.DoesNotContain("Geheimer Testplan", request);

        _model.Answer = "```json\n{\"answer\": \"kaputt\"\n```";
        Assert.Equal(HttpStatusCode.BadGateway, (await admin.PostAsJsonAsync("/api/assist/ask", new { releaseId = rid, question = "Was fehlt?" })).StatusCode);
    }
}
