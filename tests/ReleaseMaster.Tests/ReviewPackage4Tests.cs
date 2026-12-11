using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Dritte unabhängige Prüfung (11.12.2026): Fehler in Autopilot, Inventar, Verteilung und Import.</summary>
public sealed class ReviewPackage4Tests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    private static string Day(int days) => DateTime.Now.AddDays(days).ToString("yyyy-MM-dd");

    private static async Task<long> App(HttpClient c, string name, string customer, string version = "") =>
        await Flow.Id(await c.PostAsJsonAsync("/api/apps", new { name, customer, version, status = "Aktiv" }));

    [Fact]
    public async Task Autopilot_legt_jede_Immer_dabei_Applikation_an_nicht_nur_die_erste()
    {
        var a = _app.Admin();
        foreach (var name in new[] { "Virenschutz", "Core Banking", "Datensicherung" })
            (await a.PutAsJsonAsync($"/api/apps/{await App(a, name, "Musterbank AG")}/recurring", new { recurring = true })).EnsureSuccessStatusCode();
        var rid = await Flow.Release(a, "Januar", planned: Day(10), customer: "Musterbank AG");
        var plan = await a.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/autopilot");
        Assert.Equal(3, plan.GetProperty("proposals").EnumerateArray().Count(p => p.GetProperty("kind").GetString() == "recurring"));

        (await a.PostAsJsonAsync($"/api/releases/{rid}/autopilot", new { keys = (string[]?)null })).EnsureSuccessStatusCode();
        var entries = await a.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/entries");
        Assert.Equal(3, entries.GetArrayLength());

        // Ein zweiter Lauf legt nichts doppelt an.
        (await a.PostAsJsonAsync($"/api/releases/{rid}/autopilot", new { keys = (string[]?)null })).EnsureSuccessStatusCode();
        Assert.Equal(3, (await a.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/entries")).GetArrayLength());
    }

    [Fact]
    public async Task Inventar_mit_Fehler_in_der_Mitte_speichert_nichts()
    {
        var a = _app.Admin();
        var chrome = await App(a, "Google Chrome", "Musterbank AG", "157.0.0");
        var r = await a.PostAsJsonAsync("/api/apps/inventory/commit", new
        {
            file = "inv.json", computer = "SRV1", customer = "Musterbank AG",
            updates = new[] { new { appId = chrome, version = "158.0.1", found = "Google Chrome" }, new { appId = 999999L, version = "1", found = "x" } },
        });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal("157.0.0", (await a.GetFromJsonAsync<JsonElement>($"/api/apps/{chrome}")).GetProperty("version").GetString());

        // Release gibt es nicht (mehr): auch die Versionen davor bleiben unverändert.
        r = await a.PostAsJsonAsync("/api/apps/inventory/commit", new
        {
            file = "inv.json", computer = "SRV1", customer = "Musterbank AG", releaseId = 424242, month = "01.2027",
            updates = new[] { new { appId = chrome, version = "158.0.1", found = "Google Chrome" } },
            news = new[] { new { name = "Neu dazu", version = "1.0" } },
            kbs = new[] { new { id = "KB5000001", kind = "Update", installedOn = "" } },
        });
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal("157.0.0", (await a.GetFromJsonAsync<JsonElement>($"/api/apps/{chrome}")).GetProperty("version").GetString());
        Assert.Equal(1, (await a.GetFromJsonAsync<JsonElement>("/api/apps")).GetArrayLength());
    }

    [Fact]
    public async Task Gesperrte_Applikation_laesst_sich_nicht_von_Hand_einplanen()
    {
        var a = _app.Admin();
        await App(a, "Virenschutz", "Musterbank AG", "8.5.0");
        var alpina = await App(a, "Virenschutz", "Alpina Versicherung", "8.4.2");
        (await a.PutAsJsonAsync("/api/apps/target", new { name = "Virenschutz", version = "8.5.0" })).EnsureSuccessStatusCode();
        var rid = await Flow.Release(a, "Alpina Jan", planned: Day(5), customer: "Alpina Versicherung");
        (await a.PutAsJsonAsync($"/api/apps/{alpina}/hold", new { until = Day(20), reason = "Jahresabschluss" })).EnsureSuccessStatusCode();

        var r = await a.PostAsJsonAsync($"/api/apps/{alpina}/rollout", new { action = "take" });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Contains("Jahresabschluss", await r.Content.ReadAsStringAsync());
        Assert.Equal(0, (await a.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/entries")).GetArrayLength());

        (await a.PutAsJsonAsync($"/api/apps/{alpina}/hold", new { until = "" })).EnsureSuccessStatusCode();
        (await a.PostAsJsonAsync($"/api/apps/{alpina}/rollout", new { action = "take" })).EnsureSuccessStatusCode();
        Assert.Equal(1, (await a.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/entries")).GetArrayLength());
    }

    [Fact]
    public async Task Gleichwertige_Version_gilt_als_aktuell()
    {
        Assert.True(Rollouts.UpToDate("8.5", "8.5.0"));
        Assert.True(Rollouts.UpToDate("8.6", "8.5.0"));
        Assert.False(Rollouts.UpToDate("", "8.5.0"));
        Assert.False(Rollouts.UpToDate("8.4.9", "8.5.0"));

        var a = _app.Admin();
        var id = await App(a, "Virenschutz", "Musterbank AG", "8.5");
        await App(a, "Virenschutz", "Alpina Versicherung", "8.5.0");
        (await a.PutAsJsonAsync("/api/apps/target", new { name = "Virenschutz", version = "8.5.0" })).EnsureSuccessStatusCode();
        var m = await a.GetFromJsonAsync<JsonElement>("/api/apps/matrix");
        var cell = m.GetProperty("apps").EnumerateArray().Single().GetProperty("cells").EnumerateArray().Single(c => c.GetProperty("customer").GetString() == "Musterbank AG");
        Assert.Equal(Rollouts.Current, cell.GetProperty("state").GetString());
        await Flow.Release(a, "Jan", planned: Day(5), customer: "Musterbank AG");
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsJsonAsync($"/api/apps/{id}/rollout", new { action = "take" })).StatusCode);
    }

    [Fact]
    public async Task Neues_Release_uebernimmt_die_Schreibweise_des_Kunden_aus_der_Kartei()
    {
        var a = _app.Admin();
        await Flow.Release(a, "Erstes", planned: Day(5), customer: "Acme AG");
        var rid = await Flow.Release(a, "Zweites", planned: Day(35), customer: "acme ag");
        Assert.Equal("Acme AG", (await a.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}")).GetProperty("release").GetProperty("customer").GetString());
    }

    [Fact]
    public void Import_lehnt_ueberbreite_Tabellen_ab()
    {
        var csv = Encoding.UTF8.GetBytes("a" + new string(';', TableReader.MaxCols + 5) + "b\nA;B\n");
        Assert.Throws<ImportException>(() => TableReader.Read("breit.csv", new MemoryStream(csv)));
    }

    [Fact]
    public async Task Gleichzeitige_Ersteinrichtung_ergibt_einen_Administrator()
    {
        using var fresh = new AppFactory();
        var c = fresh.CreateClient();
        var code = File.ReadAllText(Path.Combine(fresh.DataDir, "ersteinrichtung.txt")).Trim();
        var body = new { login = "erste", display = "Erste", password = "ein-langes-passwort-1", code };
        var both = await Task.WhenAll(c.PostAsJsonAsync("/api/setup", body), fresh.CreateClient().PostAsJsonAsync("/api/setup", body with { login = "zweite" }));
        Assert.Single(both, r => r.IsSuccessStatusCode);
        Assert.Equal(1, fresh.ScalarLong("SELECT COUNT(*) FROM users"));
    }
}
