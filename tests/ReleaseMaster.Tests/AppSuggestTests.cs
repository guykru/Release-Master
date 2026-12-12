using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Applikationen aus angehängten Heat-Tickets vorschlagen: Abgleich, Sperren, Bestätigung, Audit.</summary>
public sealed class AppSuggestTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();
    private Db Db => _app.Services.GetRequiredService<Db>();

    [Theory]
    [InlineData("Service; Configuration Item", "Service", "Configuration Item")]
    [InlineData("A,B", "A", "B")]
    public void Spalten_werden_geteilt(string s, string a, string b) => Assert.Equal([a, b], AppSuggest.ParseColumns(s));

    [Fact]
    public void Spalten_werden_automatisch_erkannt()
    {
        var row = new Dictionary<string, string> { ["Service"] = "x", ["Configuration Item"] = "y", ["Technology"] = "z", ["Status"] = "s", ["Service Request Type"] = "q", ["Owner Team"] = "t" };
        Assert.Equal(["Service", "Configuration Item", "Technology"], AppSuggest.UsedColumns([], [row]));
        Assert.Equal(["Status"], AppSuggest.UsedColumns(["Status"], [row]));
    }

    [Fact]
    public void Werte_aus_einer_Zelle() => Assert.Equal(["E-Banking", "SAP ERP"], AppSuggest.Values("E-Banking; SAP ERP\n | E-Banking"));

    private async Task<(HttpClient Admin, long Rid, long Ebank, long Sap)> Setup()
    {
        var admin = _app.Admin();
        var rid = await Flow.Release(admin, "Dez", customer: "Musterbank AG");
        var ebank = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "E-Banking", customer = "Musterbank AG", status = "Aktiv", extra = new Dictionary<string, string> { ["Kurzname"] = "EBK" } }));
        var sap = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "SAP ERP", customer = "Musterbank AG", status = "Aktiv" }));
        await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "Fremd", customer = "Andere AG", status = "Aktiv" }));
        _app.Sql("""
            INSERT INTO heat_changes(number, status, subject, source, fetched_at, extra) VALUES
              ('4711','Approved','Patch','Export','2026-12-01','{"Service":"ebk","Configuration Item":"SAP ERP Produktion; Unbekannt"}'),
              ('4712','Approved','Fremd','Export','2026-12-01','{"Service":"Fremd"}')
            """);
        await Flow.Entry(admin, rid, new { category = "Fehlerbehebung", title = "Patch", description = "d", reference = "CHG 4711" });
        return (admin, rid, ebank, sap);
    }

    [Fact]
    public async Task Vorschlaege_aus_Service_und_CI_mit_Kurzname_und_Hinweis()
    {
        var (admin, rid, ebank, sap) = await Setup();
        var d = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/app-suggestions");
        Assert.Equal(1, d.GetProperty("tickets").GetInt32());
        var hits = d.GetProperty("hits").EnumerateArray().Select(h => h.GetProperty("appId").GetInt64()).ToList();
        Assert.Equal([ebank, sap], hits.Order().ToList().Count == 2 ? hits.OrderBy(x => x == ebank ? 0 : 1).ToList() : hits);
        Assert.Equal("Unbekannt", d.GetProperty("unclear")[0].GetProperty("value").GetString());
        // Nichts ist verknüpft, bevor jemand bestätigt.
        Assert.Equal(0, (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/apps")).GetArrayLength());
    }

    [Fact]
    public async Task Bestaetigen_verknuepft_und_schreibt_Audit_gesperrte_fehlen()
    {
        var (admin, rid, ebank, sap) = await Setup();
        Assert.Equal(System.Net.HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/apps/{sap}/hold", new { until = DateTime.Now.AddDays(5).ToString("yyyy-MM-dd"), reason = "Freeze" })).StatusCode);
        var d = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/app-suggestions");
        Assert.Single(d.GetProperty("hits").EnumerateArray());
        Assert.Contains("Gesperrt", d.GetProperty("notes")[0].GetString());
        Assert.Equal(System.Net.HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/releases/{rid}/app-suggestions/apply", new { appIds = new[] { sap } })).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/releases/{rid}/app-suggestions/apply", new { appIds = new[] { ebank } })).StatusCode);
        Assert.Equal(1, (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/apps")).GetArrayLength());
        Assert.Equal(1L, Db.Query("SELECT COUNT(*) FROM audit WHERE action='Applikationen aus Tickets bestätigt'", r => r.GetInt64(0)).Single());
        // Schon verknüpft: kein Vorschlag mehr.
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/app-suggestions")).GetProperty("hits").EnumerateArray());
    }

    [Fact]
    public async Task Eingestellte_Spalte_gilt_und_archiviertes_Release_ist_gesperrt()
    {
        var (admin, rid, _, _) = await Setup();
        Assert.Equal(System.Net.HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/app-suggestions/columns", new { columns = "Service" })).StatusCode);
        var d = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/app-suggestions");
        Assert.Single(d.GetProperty("hits").EnumerateArray());
        Assert.False(d.GetProperty("auto").GetBoolean());
        _app.Sql($"UPDATE releases SET archived_at='2026-12-10' WHERE id={rid}");
        Assert.Equal(System.Net.HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/releases/{rid}/app-suggestions/apply", new { appIds = new long[] { 1 } })).StatusCode);
    }
}
