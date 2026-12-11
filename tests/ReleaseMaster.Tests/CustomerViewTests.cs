using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Alles pro Kunde, und: ein Release zeigt nur Applikationen und Tickets seines Kunden.</summary>
public sealed class CustomerViewTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    private async Task<(HttpClient Admin, long Rid, long Own, long Foreign)> Setup()
    {
        var admin = _app.Admin();
        var rid = await Flow.Release(admin, "Dez", customer: "Musterbank AG");
        var own = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "E-Banking", customer = "Musterbank AG", status = "Aktiv" }));
        var foreign = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "Fremd", customer = "Andere AG", status = "Aktiv" }));
        _app.Sql("""
            INSERT INTO heat_changes(number, status, subject, source, fetched_at, extra) VALUES
              ('5001','Approved','Patch Bank','Export','2026-12-01','{"Organization":"Musterbank AG","Customer":"Hans Muster","Scheduled Start":"2026-12-14 22:00"}'),
              ('5002','Approved','Patch Fremd','Export','2026-12-01','{"Organization":"Andere AG","Customer":"Eva Fremd"}'),
              ('5003','Approved','Ohne Angabe','Export','2026-12-01','{}')
            """);
        _app.Sql("""
            INSERT INTO heat_incidents(number, status, subject, fetched_at, extra) VALUES
              ('9001','Active','Laufwerk weg','2026-12-01','{"Organization":"Musterbank AG"}'),
              ('9002','Resolved','VPN','2026-12-01','{"Organization":"Andere AG"}')
            """);
        return (admin, rid, own, foreign);
    }

    [Fact]
    public async Task Uebersicht_ordnet_Apps_und_Tickets_dem_Kunden_zu()
    {
        var (admin, _, _, _) = await Setup();
        var d = await admin.GetFromJsonAsync<JsonElement>("/api/customer-view");
        var items = d.GetProperty("items").EnumerateArray().ToList();
        string Cust(string type, string nr) => items.First(i => i.GetProperty("type").GetString() == type && i.GetProperty("nr").GetString() == nr).GetProperty("customer").GetString()!;
        Assert.Equal("Musterbank AG", Cust("Change", "5001"));   // «Customer» ist die Person, zählt nicht
        Assert.Equal("Andere AG", Cust("Change", "5002"));
        Assert.Equal("", Cust("Change", "5003"));
        Assert.Equal("Musterbank AG", Cust("Incident", "INC 9001"));
        Assert.True(items.First(i => i.GetProperty("nr").GetString() == "INC 9001").GetProperty("open").GetBoolean());
        Assert.False(items.First(i => i.GetProperty("nr").GetString() == "INC 9002").GetProperty("open").GetBoolean());
        Assert.Equal("2026-12-14", items.First(i => i.GetProperty("nr").GetString() == "5001").GetProperty("date").GetString());
        Assert.Contains(items, i => i.GetProperty("type").GetString() == "App" && i.GetProperty("customer").GetString() == "Andere AG");
    }

    [Fact]
    public async Task Heat_Liste_fuer_Release_zeigt_nur_Tickets_des_Kunden()
    {
        var (admin, rid, _, _) = await Setup();
        var d = await admin.GetFromJsonAsync<JsonElement>($"/api/heat/changes?forRelease={rid}");
        Assert.Equal(["5001"], d.GetProperty("changes").EnumerateArray().Select(c => c.GetProperty("number").GetString()!).ToArray());
        Assert.Equal(1, d.GetProperty("hiddenOther").GetInt32());
        Assert.Equal(1, d.GetProperty("hiddenUnknown").GetInt32());
        var all = await admin.GetFromJsonAsync<JsonElement>($"/api/heat/changes?forRelease={rid}&unassigned=true");
        Assert.Equal(2, all.GetProperty("changes").GetArrayLength());
        Assert.Equal(3, (await admin.GetFromJsonAsync<JsonElement>("/api/heat/changes")).GetProperty("changes").GetArrayLength());
        var inc = await admin.GetFromJsonAsync<JsonElement>($"/api/heat/incidents?forRelease={rid}");
        Assert.Equal(["9001"], inc.GetProperty("changes").EnumerateArray().Select(c => c.GetProperty("number").GetString()!).ToArray());
    }

    [Fact]
    public async Task Ticket_eines_anderen_Kunden_laesst_sich_nicht_anhaengen()
    {
        var (admin, rid, _, _) = await Setup();
        var bad = await admin.PostAsJsonAsync($"/api/heat/changes/5002/entry", new { releaseId = rid });
        Assert.Equal(HttpStatusCode.Conflict, bad.StatusCode);
        Assert.Contains("anderen Kunden", await bad.Content.ReadAsStringAsync());
        var many = await admin.PostAsJsonAsync("/api/heat/changes/entries", new { releaseId = rid, numbers = new[] { "5001", "5002" } });
        var r = await many.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, r.GetProperty("created").GetArrayLength());
        Assert.Equal(1, r.GetProperty("skipped").GetArrayLength());
        // Ohne erkennbaren Kunden bleibt es möglich (bewusste Wahl).
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync("/api/heat/changes/5003/entry", new { releaseId = rid })).StatusCode);
    }

    [Fact]
    public async Task Fremde_Applikation_laesst_sich_nicht_ans_Release_haengen()
    {
        var (admin, rid, own, foreign) = await Setup();
        var bad = await admin.PutAsJsonAsync($"/api/releases/{rid}/apps", new { appIds = new[] { own, foreign } });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("Andere AG", await bad.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/releases/{rid}/apps", new { appIds = new[] { own } })).StatusCode);
    }

    [Fact]
    public void Offen_ist_alles_ausser_geschlossen()
    {
        Assert.True(CustomerView.IsOpen("Active"));
        Assert.True(CustomerView.IsOpen("CAB offen"));
        Assert.False(CustomerView.IsOpen("Resolved"));
        Assert.False(CustomerView.IsOpen("Implemented"));
        Assert.False(CustomerView.IsOpen("Gelöst"));
    }
}
