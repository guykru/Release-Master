using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ReleaseMaster.Domain;
using static ReleaseMaster.Tests.Flow;

namespace ReleaseMaster.Tests;

public sealed class AppExportTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    private static object App(string name, string customer, Dictionary<string, string>? extra = null, string status = "Aktiv") => new
    {
        name, customer, version = "1.10", owner = "R. Meier", criticality = "hoch", status, vendor = "intern", dataClass = "vertraulich",
        operatingHours = "Mo-Fr 07-19", description = "Zeile eins\nZeile zwei", extra = extra ?? [],
    };

    private async Task<HttpClient> Seed()
    {
        var a = _app.Admin();
        await Id(await a.PostAsJsonAsync("/api/apps", App("CRM", "Musterbank AG", new() { ["Standort"] = "Zürich", ["Hinweis"] = "=1+1" })));
        await Id(await a.PostAsJsonAsync("/api/apps", App("Portal", "Musterbank AG", new() { ["Standort"] = "Bern" })));
        await Id(await a.PostAsJsonAsync("/api/apps", App("SIC", "Andere Bank")));
        await Id(await a.PostAsJsonAsync("/api/apps", App("Altsystem", "Musterbank AG", status: "Ausser Betrieb")));
        return a;
    }

    [Fact]
    public async Task Excel_hat_alle_Felder_und_Weitere_Angaben_als_Spalten_und_beachtet_den_Filter()
    {
        var a = await Seed();
        var r = await a.GetAsync("/api/apps/export?format=xlsx&customer=" + Uri.EscapeDataString("Musterbank AG"));
        r.EnsureSuccessStatusCode();
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", r.Content.Headers.ContentType!.MediaType);
        Assert.StartsWith("Applikationsliste-Musterbank_AG-", r.Content.Headers.ContentDisposition!.FileNameStar ?? r.Content.Headers.ContentDisposition.FileName);
        var t = Assert.Single(TableReader.Read("x.xlsx", new MemoryStream(await r.Content.ReadAsByteArrayAsync())));
        Assert.Equal(["Name", "Kunde", "Version", "Verantwortlich", "Kritikalität", "Status", "Lieferant", "Datenklasse", "Betriebszeit", "Beschreibung", "Standort", "Hinweis"], t.Header);
        // Ausser Betrieb und der andere Kunde sind nicht dabei, genau wie in der Ansicht.
        Assert.Equal(["CRM", "Portal"], t.Rows.Select(x => x[0]).Order().ToArray());
        var crm = t.Rows.Single(x => x[0] == "CRM");
        Assert.Equal("1.10", crm[2]);
        Assert.Equal("Zeile eins\nZeile zwei", crm[9]);
        Assert.Equal("Zürich", crm[10]);
        Assert.Equal("=1+1", crm[11]);
        Assert.Equal("", t.Rows.Single(x => x[0] == "Portal")[11]);

        var all = TableReader.Read("x.xlsx", new MemoryStream(await a.GetByteArrayAsync("/api/apps/export?format=xlsx&retired=true"))).Single();
        Assert.Equal(4, all.Rows.Count);
        var search = TableReader.Read("x.xlsx", new MemoryStream(await a.GetByteArrayAsync("/api/apps/export?format=xlsx&q=bern"))).Single();
        Assert.Equal("Portal", Assert.Single(search.Rows)[0]);
    }

    [Fact]
    public async Task Excel_laesst_sich_wieder_importieren_ohne_Aenderung()
    {
        var a = await Seed();
        var file = await a.GetByteArrayAsync("/api/apps/export?format=xlsx&retired=true");
        var read = await (await a.PostAsync("/api/apps/import/read?name=Applikationsliste.xlsx", new ByteArrayContent(file))).Content.ReadFromJsonAsync<JsonElement>();
        var table = read.GetProperty("tables")[0];
        Assert.Equal("app", table.GetProperty("guess").GetString());
        var mapping = table.GetProperty("mapping").EnumerateArray().Select(m => m.GetProperty("field").GetString()!).ToArray();
        Assert.Equal(["Name", "Kunde", "Version", "Verantwortlich", "Kritikalität", "Status", "Lieferant", "Datenklasse", "Betriebszeit", "Beschreibung",
            "Weitere Angaben", "Weitere Angaben"], mapping);
        var body = new
        {
            file = "Applikationsliste.xlsx", table = table.GetProperty("name").GetString(), header = table.GetProperty("header"), rows = table.GetProperty("rows"),
            lines = table.GetProperty("lines"), mapping, defaultCustomer = "", retireMissing = false, fileHash = read.GetProperty("hash").GetString(), saveTemplate = false,
        };
        var preview = await (await a.PostAsJsonAsync("/api/apps/import/preview", body)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, preview.GetProperty("new").GetInt32());
        Assert.Equal(0, preview.GetProperty("changed").GetInt32());
        Assert.Equal(0, preview.GetProperty("errors").GetInt32());
        Assert.Equal(4, preview.GetProperty("unchanged").GetInt32());
    }

    [Fact]
    public async Task Pdf_fuer_Leser_mit_Audit_Eintrag()
    {
        var a = await Seed();
        var leser = _app.As("leser", "Leser");
        var r = await leser.GetAsync("/api/apps/export?format=pdf");
        r.EnsureSuccessStatusCode();
        Assert.Equal("application/pdf", r.Content.Headers.ContentType!.MediaType);
        var pdf = await r.Content.ReadAsByteArrayAsync();
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
        var audit = await a.GetFromJsonAsync<JsonElement>("/api/audit");
        Assert.Contains(audit.EnumerateArray(), x => x.GetProperty("action").GetString() == "Applikationsliste exportiert"
            && x.GetProperty("detail").GetString()!.StartsWith("PDF, 3 Applikationen"));
        Assert.Equal(HttpStatusCode.BadRequest, (await leser.GetAsync("/api/apps/export?format=csv")).StatusCode);
    }

    [Fact]
    public void Pdf_bricht_viele_und_lange_Eintraege_auf_mehrere_Seiten_um()
    {
        var apps = Enumerable.Range(1, 120).Select(i => new AppRecord(i,
            Apps.Fields.ToDictionary(f => f.Column, f => f.Column == "status" ? "Aktiv" : f.Column == "description" ? string.Join(' ', Enumerable.Repeat("Wort", 300)) : $"{f.Label} {i}"),
            new() { ["Langer Hinweis"] = new string('x', 1000) }, "", "", "")).ToList();
        var pdf = AppExport.Pdf(apps, new AppFilter("", "", false), "Test");
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
        Assert.True(PdfSharp.Pdf.IO.PdfReader.Open(new MemoryStream(pdf), PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import).PageCount > 10);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(AppExport.Pdf([], new AppFilter("x", "", false), "Test"), 0, 4));
    }

    [Fact]
    public void Spaltenbuchstaben()
    {
        Assert.Equal("A", AppExport.Column(0));
        Assert.Equal("Z", AppExport.Column(25));
        Assert.Equal("AA", AppExport.Column(26));
        Assert.Equal("AZ", AppExport.Column(51));
    }
}
