using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

public sealed class KurznamenUnitTests
{
    [Theory]
    [InlineData("_ NetWrix Monitoring for swl-pamdb001/002, swl-pamgtw001/002 and swl-pamweb001/002 (Service Request 922320)", "NetWrix Monitoring for 6 Server")]
    [InlineData("_ Rollout CWA 2409 LTSR all Clients Ring 1-3 (Service Request 917755)", "Rollout CWA 2409 LTSR all Clients Ring 1-3")]
    [InlineData("Verbindung zu Laufwerk P funktioniert nicht mehr - Miriam Tomas", "Verbindung zu Laufwerk P funktioniert nicht mehr")]
    [InlineData("Neustart swl-prt004 nach Patch", "Neustart swl-prt004 nach Patch")]
    [InlineData("outlook startet langsam", "Outlook startet langsam")]
    [InlineData("  ", "")]
    [InlineData("___", "___")]
    public void Regel_macht_kurze_Namen(string subject, string expected) => Assert.Equal(expected, HeatNames.Suggest(subject));

    [Fact]
    public void Lange_Namen_werden_an_einer_Wortgrenze_gekuerzt()
    {
        var s = HeatNames.Suggest(string.Join(" ", Enumerable.Repeat("Wort", 40)));
        Assert.True(s.Length <= 90);
        Assert.EndsWith("Wort…", s);
    }

    [Fact]
    public void Ki_Antwort_wird_streng_geprueft()
    {
        var sent = new List<(string, string)> { ("4711", "A"), ("4712", "B") };
        var hints = AiHelp.ParseNames("""Hier: {"names":[{"number":"4711","title":"«PAM-Server: Überwachung einrichten»"},{"number":"9999","title":"X"},{"number":"4712","title":"Person 1 informieren"},{"number":"4711","title":"doppelt"}]}""", sent);
        var h = Assert.Single(hints);
        Assert.Equal("4711", h.Number);
        Assert.Equal("PAM-Server: Überwachung einrichten", h.Title);
        Assert.Empty(AiHelp.ParseNames("kein json", sent));
    }

    [Fact]
    public void Originaltitel_nur_wenn_der_Titel_abweicht()
    {
        var ch = new Dictionary<string, HeatName> { ["4711"] = new("4711", "_ Lang (Service Request 1234)", "", "", "") };
        var inc = new Dictionary<string, HeatName> { ["5001"] = new("5001", "Drucker", "", "", "") };
        Entry E(string title, string reference) => new(1, 1, "Entwurf", "Neu", title, "", "", "", "", reference, "", "", "", "", "", 1, "", "");
        Assert.Equal("_ Lang (Service Request 1234)", HeatNames.OriginalFor(E("Kurz", "4711"), ch, inc));
        Assert.Null(HeatNames.OriginalFor(E("_ Lang (Service Request 1234)", "4711"), ch, inc));
        Assert.Null(HeatNames.OriginalFor(E("Drucker", "INC 5001"), ch, inc));
        Assert.Null(HeatNames.OriginalFor(E("Ohne", ""), ch, inc));
        Assert.Equal("CHG 4711, INC 5001", HeatNames.Label("4711, INC 5001"));
    }

    [Fact]
    public void Aeltere_Fassungen_bleiben_Zeichen_fuer_Zeichen_gleich()
    {
        var e = new SealedEntry("CHG-1", "Neu", "T", "D", "", "", "", "", "", "", "", "", "Niedrig");
        var r = new SealedRelease(1, "R", "K", "v1.0", "2027-01-12", "frei", ["a"], "2027-01-01T00:00:00Z", [e]);
        var json = Seal.Serialize(r);
        Assert.DoesNotContain("specialTest", json);
        Assert.DoesNotContain("original", json);
        Assert.DoesNotContain("apps", json);
        Assert.Equal(json, Seal.Serialize(Seal.Parse(json)));
    }

    [Fact]
    public void Pdf_mit_Uebersicht_Anhang_und_Testmarke()
    {
        SealedEntry E(string reference, string title, string? test = null, string? original = null) =>
            new(reference, "Neu", title, "Beschreibung", "", "", "", "", "", "", "", "", "Mittel", null, null, test, original);
        var r = new SealedRelease(1, "R", "K", "v1.0", "2027-01-12", "frei", ["a"], DateTime.UtcNow.ToString("o"),
            [E("922320", "PAM-Server: Überwachung", "Alarme kommen an", "_ NetWrix Monitoring for swl-pamdb001/002 (Service Request 922320)"),
             E("INC 1181679", "Laufwerk P verbinden", ""), E("", "Ohne Ticket")],
            Apps: [new SealedApp("Citrix Workspace App", "2409", "Client-Team", "hoch")]);
        foreach (var a in PdfArchive.Audiences)
            Assert.True(PdfArchive.Render(r, "ABC", a).Length > 1000);
        Assert.Equal("CHG 922320", PdfArchive.Ref(r.Entries[0]));
        Assert.Equal("INC 1181679", PdfArchive.Ref(r.Entries[1]));
        Assert.Equal("", PdfArchive.Ref(r.Entries[2]));
    }
}

/// <summary>Kurznamen für Heat-Tickets, «speziell zu testen» und die mitversiegelten Applikationen über die Schnittstellen.</summary>
public sealed class KurznamenApiTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Kurzname_Testmarke_und_Fassung()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Kurznamen 2027.01");
        var csv = "ChangeNumber;Status;Subject\n81001;Approved;_ NetWrix Monitoring for swl-pamdb001/002, swl-pamgtw001/002 (Service Request 922320)\n81002;Approved;Citrix Update\n";
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/heat/import?name=c.csv&commit=true", new ByteArrayContent(Encoding.UTF8.GetBytes(csv)))).StatusCode);

        // Angezeigt wird der Vorschlag der Regel, der Betreff bleibt als «original».
        var c = (await admin.GetFromJsonAsync<JsonElement>("/api/heat/changes")).GetProperty("changes").EnumerateArray().Single(x => x.GetProperty("number").GetString() == "81001");
        Assert.Equal("NetWrix Monitoring for 4 Server", c.GetProperty("subject").GetString());
        Assert.StartsWith("_ NetWrix", c.GetProperty("original").GetString());
        Assert.Equal("", c.GetProperty("shortTitle").GetString());

        // Anhängen mit «speziell zu testen»: Titel ist der Kurzname, Hinweis bleibt beim Eintrag.
        var j = await (await admin.PostAsJsonAsync("/api/heat/changes/entries", new { releaseId = rid, numbers = new[] { "81001", "81002" }, specialTest = true, testHint = "Alarme kommen an" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, j.GetProperty("created").GetArrayLength());
        var entries = (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/entries")).EnumerateArray().ToList();
        var e = entries.Single(x => x.GetProperty("reference").GetString() == "81001");
        Assert.Equal("NetWrix Monitoring for 4 Server", e.GetProperty("title").GetString());
        Assert.True(e.GetProperty("specialTest").GetBoolean());
        Assert.Equal("Alarme kommen an", e.GetProperty("testHint").GetString());

        // Kurzname bestätigen: der Eintrag im offenen Release bekommt ihn mit, Audit hält alt und neu fest.
        var leser = app.As("kurz-leser", "Leser");
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.PutAsJsonAsync("/api/heat/changes/81001/short", new { title = "X" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/heat/changes/81001/short", new { title = new string('x', 200) })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync("/api/heat/changes/99999/short", new { title = "X" })).StatusCode);
        var s = await (await admin.PutAsJsonAsync("/api/heat/changes/81001/short", new { title = "PAM-Server: NetWrix-Überwachung einrichten" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, s.GetProperty("updated").GetInt32());
        e = (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/entries")).EnumerateArray().Single(x => x.GetProperty("reference").GetString() == "81001");
        Assert.Equal("PAM-Server: NetWrix-Überwachung einrichten", e.GetProperty("title").GetString());
        c = (await admin.GetFromJsonAsync<JsonElement>("/api/heat/changes")).GetProperty("changes").EnumerateArray().Single(x => x.GetProperty("number").GetString() == "81001");
        Assert.Equal("PAM-Server: NetWrix-Überwachung einrichten", c.GetProperty("subject").GetString());
        Assert.Contains("Kurzname gesetzt", await admin.GetStringAsync("/api/audit"));

        // Ein Eintrag, dessen Titel jemand selbst geschrieben hat, bleibt unverändert.
        var eid2 = entries.Single(x => x.GetProperty("reference").GetString() == "81002").GetProperty("id").GetInt64();
        var cur = await admin.GetFromJsonAsync<JsonElement>($"/api/entries/{eid2}");
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/entries/{eid2}", new { category = "Neu", title = "Eigener Titel", reference = "81002", rev = cur.GetProperty("rev").GetInt64(), specialTest = false })).StatusCode);
        Assert.Equal(0, (await (await admin.PutAsJsonAsync("/api/heat/changes/81002/short", new { title = "Citrix: Update" })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("updated").GetInt32());
        cur = await admin.GetFromJsonAsync<JsonElement>($"/api/entries/{eid2}");
        Assert.Equal("Eigener Titel", cur.GetProperty("title").GetString());
        Assert.False(cur.GetProperty("specialTest").GetBoolean());
        Assert.Equal("", cur.GetProperty("testHint").GetString());

        // Fassung (Entwurf): Originaltitel, Testmarke, Nummer und mitversiegelte Applikationen.
        var appId = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "NetWrix Auditor", customer = "Musterbank AG", version = "10.6" }));
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/releases/{rid}/apps", new { appIds = new[] { appId } })).StatusCode);
        var n = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/notes");
        var ne = n.GetProperty("entries").EnumerateArray().Single(x => x.GetProperty("reference").GetString() == "81001");
        Assert.Equal("CHG 81001", ne.GetProperty("number").GetString());
        Assert.Equal("Alarme kommen an", ne.GetProperty("specialTest").GetString());
        Assert.StartsWith("_ NetWrix", ne.GetProperty("original").GetString());
        Assert.Equal("10.6", n.GetProperty("release").GetProperty("apps")[0].GetProperty("version").GetString());
        var pdf = await admin.GetAsync($"/api/releases/{rid}/pdf");
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);

        // Zurücksetzen: wieder der Vorschlag der Regel.
        s = await (await admin.PutAsJsonAsync("/api/heat/changes/81001/short", new { title = "" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("NetWrix Monitoring for 4 Server", s.GetProperty("subject").GetString());
    }

    [Fact]
    public async Task Ki_Kurznamen_nur_mit_eingeschalteter_Hilfe_und_ohne_Personen()
    {
        var admin = app.Admin();
        var csv = "IncidentNumber;Status;Subject\n91001;Active;Laufwerk P geht nicht - Admin Person\n";
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/heat/import?name=i.csv&commit=true", new ByteArrayContent(Encoding.UTF8.GetBytes(csv)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/assist/heat-names", new { kind = "incidents", numbers = Array.Empty<string>(), dryRun = true })).StatusCode);
        var r = await admin.PostAsJsonAsync("/api/assist/heat-names", new { kind = "incidents", numbers = new[] { "91001" }, dryRun = true });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var req = (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("request").GetString();
        Assert.Contains("91001: Laufwerk P geht nicht", req);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.As("kurz-leser2", "Leser").PostAsJsonAsync("/api/assist/heat-names", new { kind = "incidents", numbers = new[] { "91001" }, dryRun = true })).StatusCode);
    }
}
