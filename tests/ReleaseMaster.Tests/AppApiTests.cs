using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static ReleaseMaster.Tests.Flow;

namespace ReleaseMaster.Tests;

public sealed class AppApiTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    private static object App(string name, string customer = "Musterbank AG", string criticality = "hoch") => new
    {
        name, customer, version = "1.0", owner = "R. Meier", criticality, vendor = "intern",
        extra = new Dictionary<string, string> { ["Betriebszeit Wochenende"] = "Sa 06-12" },
    };

    [Fact]
    public async Task Erfassen_Bearbeiten_und_Doppelte_ablehnen()
    {
        var a = _app.Admin();
        var id = await Id(await a.PostAsJsonAsync("/api/apps", App("CRM")));
        Assert.Equal(HttpStatusCode.Conflict, (await a.PostAsJsonAsync("/api/apps", App("crm", "MUSTERBANK AG"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsJsonAsync("/api/apps", App("X", criticality: "extrem"))).StatusCode);
        (await a.PutAsJsonAsync($"/api/apps/{id}", App("CRM", criticality: "sehr hoch"))).EnsureSuccessStatusCode();
        var app = await a.GetFromJsonAsync<JsonElement>($"/api/apps/{id}");
        Assert.Equal("sehr hoch", app.GetProperty("criticality").GetString());
        Assert.Equal("Sa 06-12", app.GetProperty("extra")[0].GetProperty("value").GetString());
        var audit = await a.GetFromJsonAsync<JsonElement>("/api/audit");
        Assert.Contains(audit.EnumerateArray(), x => x.GetProperty("action").GetString() == "Applikation geändert"
            && x.GetProperty("detail").GetString()!.Contains("Kritikalität: hoch → sehr hoch"));
    }

    [Fact]
    public async Task Mehrere_Applikationen_zu_Release_hinzufuegen_ueberspringt_Unpassende()
    {
        var a = _app.Admin();
        var crm = await Id(await a.PostAsJsonAsync("/api/apps", App("CRM")));
        var portal = await Id(await a.PostAsJsonAsync("/api/apps", App("Portal")));
        var fremd = await Id(await a.PostAsJsonAsync("/api/apps", App("SIC", "Andere Bank")));
        var gesperrt = await Id(await a.PostAsJsonAsync("/api/apps", App("Frozen")));
        var alt = await Id(await a.PostAsJsonAsync("/api/apps", App("Alt")));
        await a.PutAsJsonAsync($"/api/apps/{alt}", new { name = "Alt", customer = "Musterbank AG", version = "1", owner = "x", criticality = "hoch", status = "Ausser Betrieb" });
        (await a.PutAsJsonAsync($"/api/apps/{gesperrt}/hold", new { until = DateTime.Now.AddDays(400).ToString("yyyy-MM-dd"), reason = "Freeze" })).EnsureSuccessStatusCode();
        var rid = await Id(await a.PostAsJsonAsync("/api/releases", new { name = "R1", customer = "Musterbank AG", planned = DateTime.Now.AddDays(30).ToString("yyyy-MM-dd") }));

        var res = await a.PostAsJsonAsync($"/api/releases/{rid}/apps/add", new { appIds = new[] { crm, portal, fremd, gesperrt, alt } });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, body.GetProperty("added").GetInt32());
        Assert.Equal(3, body.GetProperty("skipped").GetArrayLength());
        var linked = await a.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/apps");
        Assert.Equal(new[] { "CRM", "Portal" }, linked.EnumerateArray().Select(x => x.GetProperty("name").GetString()!).OrderBy(x => x).ToArray());
        // Nochmals: nichts Neues
        var again = await (await a.PostAsJsonAsync($"/api/releases/{rid}/apps/add", new { appIds = new[] { crm } })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, again.GetProperty("added").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsJsonAsync($"/api/releases/{rid}/apps/add", new { appIds = Array.Empty<long>() })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.As("leser", "Leser").PostAsJsonAsync($"/api/releases/{rid}/apps/add", new { appIds = new[] { crm } })).StatusCode);
        var audit = await a.GetFromJsonAsync<JsonElement>("/api/audit");
        Assert.Contains(audit.EnumerateArray(), x => x.GetProperty("action").GetString() == "Applikationen verknüpft" && x.GetProperty("detail").GetString()!.Contains("+ CRM"));
    }

    [Fact]
    public async Task Immer_dabei_verknuepft_Applikationen_automatisch_mit_neuen_Releases_des_Kunden()
    {
        var a = _app.Admin();
        var crm = await Id(await a.PostAsJsonAsync("/api/apps", App("CRM")));
        var portal = await Id(await a.PostAsJsonAsync("/api/apps", App("Portal")));
        var fremd = await Id(await a.PostAsJsonAsync("/api/apps", App("SIC", "Andere Bank")));
        var alt = await Id(await a.PostAsJsonAsync("/api/apps", App("Alt")));
        (await a.PutAsJsonAsync($"/api/apps/{crm}/recurring", new { recurring = true })).EnsureSuccessStatusCode();
        (await a.PutAsJsonAsync($"/api/apps/{fremd}/recurring", new { recurring = true })).EnsureSuccessStatusCode();
        (await a.PutAsJsonAsync($"/api/apps/{alt}/recurring", new { recurring = true })).EnsureSuccessStatusCode();
        var oldAlt = await a.GetFromJsonAsync<JsonElement>($"/api/apps/{alt}");
        Assert.True(oldAlt.GetProperty("recurring").GetBoolean());
        await a.PutAsJsonAsync($"/api/apps/{alt}", new { name = "Alt", customer = "Musterbank AG", version = "1", owner = "x", criticality = "hoch", status = "Ausser Betrieb" });

        // Ohne Auswahl: nur aktive «Immer dabei»-Applikationen dieses Kunden
        var r1 = await Id(await a.PostAsJsonAsync("/api/releases", new { name = "R1", customer = "musterbank ag", planned = "2027-01-15" }));
        var linked = await a.GetFromJsonAsync<JsonElement>($"/api/releases/{r1}/apps");
        Assert.Equal(new[] { "CRM" }, linked.EnumerateArray().Select(x => x.GetProperty("name").GetString()!).ToArray());

        // Mit Auswahl: genau diese, fremde Kunden werden ignoriert
        var r2 = await Id(await a.PostAsJsonAsync("/api/releases", new { name = "R2", customer = "Musterbank AG", planned = "", appIds = new[] { portal, fremd } }));
        var linked2 = await a.GetFromJsonAsync<JsonElement>($"/api/releases/{r2}/apps");
        Assert.Equal(new[] { "Portal" }, linked2.EnumerateArray().Select(x => x.GetProperty("name").GetString()!).ToArray());

        // Zurücknehmen, ohne Kunde nicht möglich, Leser darf nicht
        (await a.PutAsJsonAsync($"/api/apps/{crm}/recurring", new { recurring = false })).EnsureSuccessStatusCode();
        var r3 = await Id(await a.PostAsJsonAsync("/api/releases", new { name = "R3", customer = "Musterbank AG", planned = "" }));
        Assert.Empty((await a.GetFromJsonAsync<JsonElement>($"/api/releases/{r3}/apps")).EnumerateArray());
        var ohne = await Id(await a.PostAsJsonAsync("/api/apps", App("Ohne", customer: "")));
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PutAsJsonAsync($"/api/apps/{ohne}/recurring", new { recurring = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.As("leser", "Leser").PutAsJsonAsync($"/api/apps/{crm}/recurring", new { recurring = true })).StatusCode);
        var audit = await a.GetFromJsonAsync<JsonElement>("/api/audit");
        Assert.Contains(audit.EnumerateArray(), x => x.GetProperty("action").GetString() == "Applikation «Immer dabei» gesetzt");
    }

    [Fact]
    public async Task Rollen_Leser_liest_Autor_importiert_nur_Admin_loescht()
    {
        var a = _app.Admin();
        var id = await Id(await a.PostAsJsonAsync("/api/apps", App("CRM")));
        var leser = _app.As("leser", "Leser");
        Assert.Single((await leser.GetFromJsonAsync<JsonElement>("/api/apps")).EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.PostAsJsonAsync("/api/apps", App("Neu"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.PostAsync("/api/apps/import/read?name=a.csv", new StringContent("Name\nX"))).StatusCode);
        var autor = _app.As("autor", "Autor");
        Assert.Equal(HttpStatusCode.Forbidden, (await autor.DeleteAsync($"/api/apps/{id}")).StatusCode);
        (await a.DeleteAsync($"/api/apps/{id}")).EnsureSuccessStatusCode();
        Assert.Empty((await a.GetFromJsonAsync<JsonElement>("/api/apps")).EnumerateArray());
    }

    [Fact]
    public async Task Mehrere_loeschen_nur_Admin_mit_einem_Audit_Eintrag()
    {
        var a = _app.Admin();
        var x = await Id(await a.PostAsJsonAsync("/api/apps", App("CRM")));
        var y = await Id(await a.PostAsJsonAsync("/api/apps", App("ERP")));
        var z = await Id(await a.PostAsJsonAsync("/api/apps", App("DMS")));
        var autor = _app.As("autor", "Autor");
        Assert.Equal(HttpStatusCode.Forbidden, (await autor.PostAsJsonAsync("/api/apps/delete", new { appIds = new[] { x } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsJsonAsync("/api/apps/delete", new { appIds = Array.Empty<long>() })).StatusCode);
        var res = await (await a.PostAsJsonAsync("/api/apps/delete", new { appIds = new[] { x, y, 9999 } })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, res.GetProperty("deleted").GetInt32());
        var left = (await a.GetFromJsonAsync<JsonElement>("/api/apps")).EnumerateArray().ToList();
        Assert.Equal(z, Assert.Single(left).GetProperty("id").GetInt64());
        var audit = await a.GetFromJsonAsync<JsonElement>("/api/audit");
        Assert.Single(audit.EnumerateArray(), e => e.GetProperty("action").GetString() == "Applikationen gelöscht"
            && e.GetProperty("detail").GetString()!.StartsWith("2: "));
    }

    [Fact]
    public async Task Import_aus_Excel_ueber_alle_Schritte_und_Vorlage_beim_zweiten_Mal()
    {
        var a = _app.Admin();
        var file = TableReaderTests.Xlsx(("Apps", [["Applikation", "Version", "Mandant", "Kritikalität", "Notiz"], ["Kernbanken", "2026.12", "Musterbank AG", "Stufe 1", "x"], ["Portal", "8.2", "", "3", ""]], []));
        var read = await (await a.PostAsync("/api/apps/import/read?name=Liste.xlsx", new ByteArrayContent(file))).Content.ReadFromJsonAsync<JsonElement>();
        var table = read.GetProperty("tables")[0];
        Assert.Equal("Blatt «Apps»", table.GetProperty("name").GetString());
        Assert.False(table.GetProperty("template").GetBoolean());
        var mapping = table.GetProperty("mapping").EnumerateArray().Select(m => m.GetProperty("field").GetString()!).ToArray();
        Assert.Equal(["Name", "Version", "Kunde", "Kritikalität", "Weitere Angaben"], mapping);
        mapping[4] = "Nicht übernehmen";

        var body = new
        {
            file = "Liste.xlsx", table = "Blatt «Apps»", header = table.GetProperty("header"), rows = table.GetProperty("rows"), lines = table.GetProperty("lines"),
            mapping, defaultCustomer = "Musterbank AG", retireMissing = false, fileHash = read.GetProperty("hash").GetString(), saveTemplate = true,
        };
        var preview = await (await a.PostAsJsonAsync("/api/apps/import/preview", body)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, preview.GetProperty("new").GetInt32());
        Assert.Empty((await a.GetFromJsonAsync<JsonElement>("/api/apps")).EnumerateArray());

        var saved = await a.PostAsJsonAsync("/api/apps/import/commit", body);
        saved.EnsureSuccessStatusCode();
        var apps = await a.GetFromJsonAsync<JsonElement>("/api/apps");
        Assert.Equal(2, apps.GetArrayLength());
        Assert.Contains(apps.EnumerateArray(), x => x.GetProperty("name").GetString() == "Portal" && x.GetProperty("criticality").GetString() == "mittel");

        var again = await (await a.PostAsync("/api/apps/import/read?name=Liste.xlsx", new ByteArrayContent(file))).Content.ReadFromJsonAsync<JsonElement>();
        var t2 = again.GetProperty("tables")[0];
        Assert.True(t2.GetProperty("template").GetBoolean());
        Assert.Equal("Nicht übernehmen", t2.GetProperty("mapping")[4].GetProperty("field").GetString());
    }

    [Fact]
    public async Task Import_meldet_Datei_ohne_Tabelle_verstaendlich()
    {
        var r = await _app.Admin().PostAsync("/api/apps/import/read?name=text.docx", new ByteArrayContent(TableReaderTests.DocxTables(("p", "Nur Text"))));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("keine Tabelle", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Release_verknuepft_Applikationen_und_Detail_zeigt_das_Release()
    {
        var a = _app.Admin();
        var rid = await Release(a, "Kernbankenplattform 2026.12", "2099-12-19");
        var crm = await Id(await a.PostAsJsonAsync("/api/apps", App("CRM")));
        var sic = await Id(await a.PostAsJsonAsync("/api/apps", App("SIC")));
        (await a.PutAsJsonAsync($"/api/releases/{rid}/apps", new { appIds = new[] { crm, sic } })).EnsureSuccessStatusCode();
        (await a.PutAsJsonAsync($"/api/releases/{rid}/apps", new { appIds = new[] { crm } })).EnsureSuccessStatusCode();
        var linked = await a.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/apps");
        Assert.Equal("CRM", Assert.Single(linked.EnumerateArray()).GetProperty("name").GetString());
        var detail = await a.GetFromJsonAsync<JsonElement>($"/api/apps/{crm}");
        Assert.Equal("Kernbankenplattform 2026.12", detail.GetProperty("releases")[0].GetProperty("name").GetString());
        Assert.Equal("2099-12-19", detail.GetProperty("nextRelease").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PutAsJsonAsync($"/api/releases/{rid}/apps", new { appIds = new[] { 9999L } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.As("leser2", "Leser").PutAsJsonAsync($"/api/releases/{rid}/apps", new { appIds = new long[0] })).StatusCode);
    }
}
