using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

public sealed class ListsTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    [Fact]
    public void Word_behaelt_Absaetze_in_Zellen_und_Kopf_bleibt_einzeilig()
    {
        var file = TableReaderTests.DocxTables(("t", new[] { new[] { "Ort, Datum\nVerwaltungsrat", "Max Muster\nPräsident" } }));
        var t = Assert.Single(TableReader.Read("u.docx", new MemoryStream(file)));
        Assert.Empty(t.Rows);
        Assert.Equal("Ort, Datum Verwaltungsrat", t.Header[0]);
        Assert.Equal("Max Muster\nPräsident", t.HeaderCells[1]);
        Assert.Equal("form", AppImport.Guess(t));
    }

    [Fact]
    public void Formular_aus_Unterschriftszeilen_und_aus_zwei_Spalten()
    {
        var sign = Lists.FormPairs([["Max Muster\nPräsident des Verwaltungsrates", "Erika Beispiel\nRevisionsstelle"], ["", "Zürich"]]);
        Assert.Equal([new FormPair("Präsident des Verwaltungsrates", "Max Muster"), new FormPair("Revisionsstelle", "Erika Beispiel"), new FormPair("Feld 3", "Zürich")], sign);
        var pairs = Lists.FormPairs([["Projekt", "Kernbanken"], ["Leitung", "R. Meier"]]);
        Assert.Equal([new FormPair("Projekt", "Kernbanken"), new FormPair("Leitung", "R. Meier")], pairs);
    }

    [Fact]
    public void Vorschlag_je_Blatt_Applikationen_Liste_oder_Formular()
    {
        var apps = new SourceTable("A", ["Applikation", "Version", "Mandant", "Kritikalität"], [["x", "1", "y", "hoch"]], [2], ["Applikation", "Version", "Mandant", "Kritikalität"]);
        var server = new SourceTable("S", ["Hostname", "IP", "OS"], [["srv1", "10.0.0.1", "Linux"]], [2], ["Hostname", "IP", "OS"]);
        Assert.Equal("app", AppImport.Guess(apps));
        Assert.Equal("list", AppImport.Guess(server));
        string[] hosts = ["Hostname", "IP-Adresse", "Betriebssystem", "Standort", "Applikation", "Patch-Fenster", "Verantwortlich"];
        Assert.Equal("list", AppImport.Guess(new SourceTable("H", hosts, [hosts], [2], hosts)));
    }

    private static object ListBody(string name, string[] header, string[][] rows, string key = "", string kind = "Tabelle") => new
    {
        file = "Inventar.xlsx", table = "Blatt «" + name + "»", name, kind, header, rows, lines = rows.Select((_, i) => i + 2).ToArray(), key, fileHash = "AB",
    };

    [Fact]
    public async Task Liste_mit_Schluessel_aktualisiert_ohne_Schluessel_ersetzt()
    {
        var a = _app.Admin();
        string[] h = ["Hostname", "IP", "OS"];
        var first = ListBody("Server", h, [["srv1", "10.0.0.1", "Linux"], ["srv2", "10.0.0.2", "Windows"], ["", "x", ""], ["SRV1", "1.1.1.1", ""]], "Hostname");
        var p = await (await a.PostAsJsonAsync("/api/lists/import/preview", first)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, p.GetProperty("new").GetInt32());
        Assert.Equal(2, p.GetProperty("skipped").GetInt32());
        Assert.Empty((await a.GetFromJsonAsync<JsonElement>("/api/lists")).EnumerateArray());

        (await a.PostAsJsonAsync("/api/import/commit-all", new { lists = new[] { first } })).EnsureSuccessStatusCode();
        var second = ListBody("Server", ["Hostname", "OS", "Standort"], [["srv1", "", "RZ Nord"], ["srv3", "Linux", "RZ Süd"]], "Hostname");
        var p2 = await (await a.PostAsJsonAsync("/api/lists/import/preview", second)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, p2.GetProperty("new").GetInt32());
        Assert.Equal(1, p2.GetProperty("updated").GetInt32());
        (await a.PostAsJsonAsync("/api/import/commit-all", new { lists = new[] { second } })).EnsureSuccessStatusCode();

        var head = Assert.Single((await a.GetFromJsonAsync<JsonElement>("/api/lists")).EnumerateArray());
        Assert.Equal(["Hostname", "IP", "OS", "Standort"], head.GetProperty("columns").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal(3, head.GetProperty("rows").GetInt32());
        var list = await a.GetFromJsonAsync<JsonElement>($"/api/lists/{head.GetProperty("id").GetInt64()}");
        var srv1 = list.GetProperty("rows")[0].GetProperty("cells");
        Assert.Equal("Linux", srv1.GetProperty("OS").GetString());
        Assert.Equal("RZ Nord", srv1.GetProperty("Standort").GetString());

        var replace = ListBody("server", h, [["neu", "", ""]]);
        var p3 = await (await a.PostAsJsonAsync("/api/lists/import/preview", replace)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("ersetzt", p3.GetProperty("message").GetString());
        (await a.PostAsJsonAsync("/api/import/commit-all", new { lists = new[] { replace } })).EnsureSuccessStatusCode();
        Assert.Equal(1, (await a.GetFromJsonAsync<JsonElement>("/api/lists"))[0].GetProperty("rows").GetInt32());
    }

    [Fact]
    public async Task Alle_Blaetter_in_einem_Schritt_und_bei_Fehler_nichts()
    {
        var a = _app.Admin();
        var app = new
        {
            file = "Inventar.xlsx", table = "Blatt «Apps»", header = new[] { "Applikation", "Mandant" }, rows = new[] { new[] { "CRM", "Musterbank AG" } }, lines = new[] { 2 },
            mapping = new[] { "Name", "Kunde" }, defaultCustomer = "", retireMissing = false, fileHash = "AB", saveTemplate = false,
        };
        var form = ListBody("Unterzeichnung", ["Spalte 1"], [["Max Muster\nPräsident"]], kind: "Formular");
        var bad = ListBody("Kaputt", ["A", "a"], [["1", "2"]]);
        var r = await a.PostAsJsonAsync("/api/import/commit-all", new { apps = new[] { app }, lists = new[] { form, bad } });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("zwei Spalten mit demselben Namen", await r.Content.ReadAsStringAsync());
        Assert.Empty((await a.GetFromJsonAsync<JsonElement>("/api/apps")).EnumerateArray());
        Assert.Empty((await a.GetFromJsonAsync<JsonElement>("/api/lists")).EnumerateArray());

        var dup = await a.PostAsJsonAsync("/api/import/commit-all", new { lists = new[] { form, ListBody("unterzeichnung", ["X"], [["1"]]) } });
        Assert.Equal(HttpStatusCode.BadRequest, dup.StatusCode);

        var ok = await (await a.PostAsJsonAsync("/api/import/commit-all", new { apps = new[] { app }, lists = new[] { form } })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, ok.GetProperty("apps")[0].GetProperty("result").GetProperty("new").GetInt32());
        var lists = await a.GetFromJsonAsync<JsonElement>("/api/lists");
        var f = Assert.Single(lists.EnumerateArray());
        Assert.Equal("Formular", f.GetProperty("kind").GetString());
        var detail = await a.GetFromJsonAsync<JsonElement>($"/api/lists/{f.GetProperty("id").GetInt64()}");
        Assert.Equal("Präsident", detail.GetProperty("rows")[0].GetProperty("cells").GetProperty("Feld").GetString());
        Assert.Equal("Max Muster", detail.GetProperty("rows")[0].GetProperty("cells").GetProperty("Wert").GetString());
        var audit = await a.GetFromJsonAsync<JsonElement>("/api/audit");
        Assert.Contains(audit.EnumerateArray(), x => x.GetProperty("action").GetString() == "Liste importiert");
    }

    [Fact]
    public async Task Rollen_Leser_liest_Autor_importiert_nur_Admin_loescht()
    {
        var a = _app.Admin();
        (await a.PostAsJsonAsync("/api/import/commit-all", new { lists = new[] { ListBody("Server", ["Host"], [["srv1"]]) } })).EnsureSuccessStatusCode();
        var id = (await a.GetFromJsonAsync<JsonElement>("/api/lists"))[0].GetProperty("id").GetInt64();
        var leser = _app.As("leser", "Leser");
        Assert.Single((await leser.GetFromJsonAsync<JsonElement>("/api/lists")).EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.PostAsJsonAsync("/api/import/commit-all", new { lists = new[] { ListBody("X", ["A"], [["1"]]) } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.PostAsJsonAsync("/api/lists/import/preview", ListBody("X", ["A"], [["1"]]))).StatusCode);
        var autor = _app.As("autor", "Autor");
        Assert.Equal(HttpStatusCode.Forbidden, (await autor.DeleteAsync($"/api/lists/{id}")).StatusCode);
        (await a.DeleteAsync($"/api/lists/{id}")).EnsureSuccessStatusCode();
        Assert.Empty((await a.GetFromJsonAsync<JsonElement>("/api/lists")).EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync($"/api/lists/{id}")).StatusCode);
    }
}
