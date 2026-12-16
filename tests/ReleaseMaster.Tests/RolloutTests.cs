using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Gleiche Applikation bei mehreren Kunden: Zielversion, Vorschlag je Kunde, Sperre, Übersicht App × Kunde (Schema 13).</summary>
public sealed class RolloutTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    private static string Day(int days) => AppClock.Now.AddDays(days).ToString("yyyy-MM-dd");

    private static async Task<long> App(HttpClient c, string name, string customer, string version) =>
        await Flow.Id(await c.PostAsJsonAsync("/api/apps", new { name, customer, version, status = "Aktiv" }));

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        if (!r.IsSuccessStatusCode) throw new Exception($"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static JsonElement Cell(JsonElement matrix, string app, string customer) => matrix.GetProperty("apps").EnumerateArray()
        .Single(a => a.GetProperty("name").GetString() == app).GetProperty("cells").EnumerateArray()
        .Single(c => c.GetProperty("customer").GetString() == customer);

    private static string State(JsonElement matrix, string app, string customer) => Cell(matrix, app, customer).GetProperty("state").GetString()!;

    [Theory]
    [InlineData("8.10", "8.9", 1)]
    [InlineData("8.5.0", "8.5", 0)]
    [InlineData("2411", "2409", 1)]
    [InlineData("1.2.3-beta", "1.2.3-rc", -1)]
    [InlineData("6.3.1", "6.3.2", -1)]
    [InlineData("8.10", "8.9a", 1)]
    [InlineData("8.9a", "8.9", 1)]
    [InlineData("8.9b", "8.9a", 1)]
    [InlineData("8.5.0-beta", "8.5.0", -1)]
    [InlineData("8.5.0", "8.5.0-rc1", 1)]
    public void Versionen_vergleichen(string a, string b, int expected) => Assert.Equal(expected, Rollouts.Compare(a, b));

    [Fact]
    public async Task Zielversion_zeigt_pro_Kunde_wer_nachziehen_muss()
    {
        var a = _app.Admin();
        await App(a, "Virenschutz", "Musterbank AG", "8.5.0");
        await App(a, "Virenschutz", "Alpina Versicherung", "8.4.2");
        await App(a, "Virenschutz", "Seeland Kantonalbank", "8.4.2");
        await App(a, "Core Banking", "Musterbank AG", "24.4");

        var m = await a.GetFromJsonAsync<JsonElement>("/api/apps/matrix");
        Assert.Equal(3, m.GetProperty("customers").GetArrayLength());
        Assert.Equal("ohne Ziel", State(m, "Virenschutz", "Alpina Versicherung"));

        (await a.PutAsJsonAsync("/api/apps/target", new { name = "virenschutz", version = "8.5.0" })).EnsureSuccessStatusCode();
        m = await a.GetFromJsonAsync<JsonElement>("/api/apps/matrix");
        Assert.Equal(Rollouts.Current, State(m, "Virenschutz", "Musterbank AG"));
        Assert.Equal(Rollouts.Open, State(m, "Virenschutz", "Alpina Versicherung"));
        var vs = m.GetProperty("apps").EnumerateArray().Single(x => x.GetProperty("name").GetString() == "Virenschutz");
        Assert.Equal("8.5.0", vs.GetProperty("target").GetString());
        Assert.Equal(2, vs.GetProperty("open").GetInt32());

        var audit = await a.GetFromJsonAsync<JsonElement>("/api/audit");
        Assert.Contains(audit.EnumerateArray(), x => x.GetProperty("action").GetString() == "Zielversion gesetzt"
            && x.GetProperty("detail").GetString()!.Contains("2 Kunden ohne diese Version"));
    }

    [Fact]
    public async Task Autopilot_schlaegt_neue_Version_vor_und_vermerkt_sie_als_eingeplant()
    {
        var a = _app.Admin();
        await App(a, "Virenschutz", "Musterbank AG", "8.5.0");
        var alpina = await App(a, "Virenschutz", "Alpina Versicherung", "8.4.2");
        (await a.PutAsJsonAsync("/api/apps/target", new { name = "Virenschutz", version = "8.5.0" })).EnsureSuccessStatusCode();
        var rid = await Flow.Release(a, "Alpina 1", planned: Day(10), customer: "Alpina Versicherung");
        var other = await Flow.Release(a, "Muster 1", planned: Day(10), customer: "Musterbank AG");

        var plan = await a.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/autopilot");
        var p = plan.GetProperty("proposals").EnumerateArray().Single(x => x.GetProperty("kind").GetString() == "rollout");
        Assert.Equal("Virenschutz 8.4.2 → 8.5.0", p.GetProperty("title").GetString());
        Assert.Equal("Neue Version", p.GetProperty("source").GetString());
        // Musterbank hat die Version schon: kein Vorschlag.
        var plan2 = await a.GetFromJsonAsync<JsonElement>($"/api/releases/{other}/autopilot");
        Assert.DoesNotContain(plan2.GetProperty("proposals").EnumerateArray(), x => x.GetProperty("kind").GetString() == "rollout");

        await Json(await a.PostAsJsonAsync($"/api/releases/{rid}/autopilot", new { keys = new[] { p.GetProperty("key").GetString() } }));
        var apps = await a.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/apps");
        Assert.Contains(apps.EnumerateArray(), x => x.GetProperty("id").GetInt64() == alpina);
        var m = await a.GetFromJsonAsync<JsonElement>("/api/apps/matrix");
        Assert.Equal(Rollouts.Planned, State(m, "Virenschutz", "Alpina Versicherung"));
        Assert.Equal(rid, Cell(m, "Virenschutz", "Alpina Versicherung").GetProperty("release").GetProperty("id").GetInt64());
        // Eingeplant: kein zweiter Vorschlag im selben Release.
        plan = await a.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/autopilot");
        Assert.DoesNotContain(plan.GetProperty("proposals").EnumerateArray(), x => x.GetProperty("kind").GetString() == "rollout");
    }

    [Fact]
    public async Task Jeder_Kunde_wird_einzeln_entschieden()
    {
        var a = _app.Admin();
        await App(a, "Virenschutz", "Musterbank AG", "8.5.0");
        var alpina = await App(a, "Virenschutz", "Alpina Versicherung", "8.4.2");
        var rhein = await App(a, "Virenschutz", "Rhein Treuhand", "8.4.2");
        var seeland = await App(a, "Virenschutz", "Seeland Kantonalbank", "8.4.2");
        (await a.PutAsJsonAsync("/api/apps/target", new { name = "Virenschutz", version = "8.5.0" })).EnsureSuccessStatusCode();
        var r1 = await Flow.Release(a, "Alpina Jan", planned: Day(5), customer: "Alpina Versicherung");
        var rh1 = await Flow.Release(a, "Rhein Jan", planned: Day(5), customer: "Rhein Treuhand");
        var rh2 = await Flow.Release(a, "Rhein Feb", planned: Day(35), customer: "Rhein Treuhand");

        // Übernehmen: Eintrag im nächsten Release, unbestätigt, Applikation verknüpft.
        var take = await Json(await a.PostAsJsonAsync($"/api/apps/{alpina}/rollout", new { action = "take" }));
        Assert.Equal(r1, take.GetProperty("releaseId").GetInt64());
        var entries = await a.GetFromJsonAsync<JsonElement>($"/api/releases/{r1}/entries");
        var e = Assert.Single(entries.EnumerateArray());
        Assert.Equal("Virenschutz 8.4.2 → 8.5.0", e.GetProperty("title").GetString());
        // Zweimal übernehmen legt keinen zweiten Eintrag an.
        await Json(await a.PostAsJsonAsync($"/api/apps/{alpina}/rollout", new { action = "take" }));
        Assert.Single((await a.GetFromJsonAsync<JsonElement>($"/api/releases/{r1}/entries")).EnumerateArray());

        // Verschieben: nicht im nächsten, aber im übernächsten Release vorgeschlagen.
        await Json(await a.PostAsJsonAsync($"/api/apps/{rhein}/rollout", new { action = "later" }));
        Assert.DoesNotContain((await a.GetFromJsonAsync<JsonElement>($"/api/releases/{rh1}/autopilot")).GetProperty("proposals").EnumerateArray(),
            x => x.GetProperty("kind").GetString() == "rollout");
        Assert.Contains((await a.GetFromJsonAsync<JsonElement>($"/api/releases/{rh2}/autopilot")).GetProperty("proposals").EnumerateArray(),
            x => x.GetProperty("kind").GetString() == "rollout");

        // Auslassen braucht einen Grund.
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsJsonAsync($"/api/apps/{seeland}/rollout", new { action = "skip" })).StatusCode);
        await Json(await a.PostAsJsonAsync($"/api/apps/{seeland}/rollout", new { action = "skip", reason = "Lizenz läuft aus" }));

        var m = await a.GetFromJsonAsync<JsonElement>("/api/apps/matrix");
        Assert.Equal(Rollouts.Planned, State(m, "Virenschutz", "Alpina Versicherung"));
        Assert.Equal(Rollouts.Later, State(m, "Virenschutz", "Rhein Treuhand"));
        Assert.Equal(Rollouts.Skipped, State(m, "Virenschutz", "Seeland Kantonalbank"));
        Assert.Contains("Lizenz", Cell(m, "Virenschutz", "Seeland Kantonalbank").GetProperty("note").GetString());

        // Zurücksetzen macht wieder offen.
        await Json(await a.PostAsJsonAsync($"/api/apps/{seeland}/rollout", new { action = "reset" }));
        m = await a.GetFromJsonAsync<JsonElement>("/api/apps/matrix");
        Assert.Equal(Rollouts.Open, State(m, "Virenschutz", "Seeland Kantonalbank"));

        var audit = (await a.GetFromJsonAsync<JsonElement>("/api/audit")).EnumerateArray().Select(x => x.GetProperty("action").GetString()).ToList();
        Assert.Contains("Verteilung eingeplant", audit);
        Assert.Contains("Verteilung verschoben", audit);
        Assert.Contains("Verteilung ausgelassen", audit);
        Assert.Contains("Verteilung zurückgesetzt", audit);
    }

    [Fact]
    public async Task Ohne_offenes_Release_kommt_eine_klare_Meldung()
    {
        var a = _app.Admin();
        await App(a, "Virenschutz", "Musterbank AG", "8.5.0");
        var alpina = await App(a, "Virenschutz", "Alpina Versicherung", "8.4.2");
        (await a.PutAsJsonAsync("/api/apps/target", new { name = "Virenschutz", version = "8.5.0" })).EnsureSuccessStatusCode();
        var r = await a.PostAsJsonAsync($"/api/apps/{alpina}/rollout", new { action = "take" });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Contains("kein offenes Release", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Gesperrter_Kunde_bekommt_keinen_Vorschlag_und_haelt_die_anderen_nicht_auf()
    {
        var a = _app.Admin();
        await App(a, "Virenschutz", "Musterbank AG", "8.5.0");
        var alpina = await App(a, "Virenschutz", "Alpina Versicherung", "8.4.2");
        await App(a, "Virenschutz", "Rhein Treuhand", "8.4.2");
        (await a.PutAsJsonAsync("/api/apps/target", new { name = "Virenschutz", version = "8.5.0" })).EnsureSuccessStatusCode();
        var ra = await Flow.Release(a, "Alpina Jan", planned: Day(5), customer: "Alpina Versicherung");
        var rr = await Flow.Release(a, "Rhein Jan", planned: Day(5), customer: "Rhein Treuhand");

        Assert.Equal(HttpStatusCode.BadRequest, (await a.PutAsJsonAsync($"/api/apps/{alpina}/hold", new { until = Day(20) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PutAsJsonAsync($"/api/apps/{alpina}/hold", new { until = Day(-1), reason = "x" })).StatusCode);
        (await a.PutAsJsonAsync($"/api/apps/{alpina}/hold", new { until = Day(20), reason = "Jahresabschluss" })).EnsureSuccessStatusCode();

        Assert.DoesNotContain((await a.GetFromJsonAsync<JsonElement>($"/api/releases/{ra}/autopilot")).GetProperty("proposals").EnumerateArray(),
            x => x.GetProperty("kind").GetString() == "rollout");
        Assert.Contains((await a.GetFromJsonAsync<JsonElement>($"/api/releases/{rr}/autopilot")).GetProperty("proposals").EnumerateArray(),
            x => x.GetProperty("kind").GetString() == "rollout");
        var m = await a.GetFromJsonAsync<JsonElement>("/api/apps/matrix");
        Assert.Equal(Rollouts.Held, State(m, "Virenschutz", "Alpina Versicherung"));
        Assert.Equal("Jahresabschluss", (await a.GetFromJsonAsync<JsonElement>($"/api/apps/{alpina}")).GetProperty("holdReason").GetString());

        // Ein Release nach Ablauf der Sperre bekommt den Vorschlag wieder.
        var later = await Flow.Release(a, "Alpina Feb", planned: Day(30), customer: "Alpina Versicherung");
        Assert.Contains((await a.GetFromJsonAsync<JsonElement>($"/api/releases/{later}/autopilot")).GetProperty("proposals").EnumerateArray(),
            x => x.GetProperty("kind").GetString() == "rollout");

        (await a.PutAsJsonAsync($"/api/apps/{alpina}/hold", new { until = "" })).EnsureSuccessStatusCode();
        m = await a.GetFromJsonAsync<JsonElement>("/api/apps/matrix");
        Assert.Equal(Rollouts.Open, State(m, "Virenschutz", "Alpina Versicherung"));
    }

    [Fact]
    public async Task Neue_Version_im_Inventar_wird_Ziel_fuer_alle_anderen_Kunden()
    {
        var a = _app.Admin();
        var muster = await App(a, "Virenschutz", "Musterbank AG", "8.4.2");
        await App(a, "Virenschutz", "Alpina Versicherung", "8.4.2");
        (await a.PostAsJsonAsync("/api/apps/inventory/commit", new
        {
            file = "inv.json", computer = "AV-MGMT01", customer = "Musterbank AG",
            updates = new[] { new { appId = muster, version = "8.5.0", found = "Virenschutz" } },
        })).EnsureSuccessStatusCode();
        var m = await a.GetFromJsonAsync<JsonElement>("/api/apps/matrix");
        var vs = m.GetProperty("apps").EnumerateArray().Single(x => x.GetProperty("name").GetString() == "Virenschutz");
        Assert.Equal("8.5.0", vs.GetProperty("target").GetString());
        Assert.Contains("Inventar AV-MGMT01", vs.GetProperty("targetSource").GetString());
        Assert.Equal(Rollouts.Current, State(m, "Virenschutz", "Musterbank AG"));
        Assert.Equal(Rollouts.Open, State(m, "Virenschutz", "Alpina Versicherung"));

        // Ein älterer Stand im Inventar setzt das Ziel nicht zurück.
        (await a.PostAsJsonAsync("/api/apps/inventory/commit", new
        {
            file = "alt.json", computer = "AV-MGMT01", customer = "Musterbank AG",
            updates = new[] { new { appId = muster, version = "8.4.9", found = "Virenschutz" } },
        })).EnsureSuccessStatusCode();
        m = await a.GetFromJsonAsync<JsonElement>("/api/apps/matrix");
        Assert.Equal("8.5.0", m.GetProperty("apps").EnumerateArray().Single(x => x.GetProperty("name").GetString() == "Virenschutz").GetProperty("target").GetString());
    }

    [Fact]
    public async Task Geloeschtes_Release_macht_die_Verteilung_wieder_offen()
    {
        var a = _app.Admin();
        await App(a, "Virenschutz", "Musterbank AG", "8.5.0");
        var alpina = await App(a, "Virenschutz", "Alpina Versicherung", "8.4.2");
        (await a.PutAsJsonAsync("/api/apps/target", new { name = "Virenschutz", version = "8.5.0" })).EnsureSuccessStatusCode();
        var rid = await Flow.Release(a, "Alpina Jan", planned: Day(5), customer: "Alpina Versicherung");
        await Json(await a.PostAsJsonAsync($"/api/apps/{alpina}/rollout", new { action = "take" }));
        var del = new HttpRequestMessage(HttpMethod.Delete, $"/api/releases/{rid}") { Content = JsonContent.Create(new { confirm = "Alpina Jan" }) };
        (await a.SendAsync(del)).EnsureSuccessStatusCode();
        var m = await a.GetFromJsonAsync<JsonElement>("/api/apps/matrix");
        Assert.Equal(Rollouts.Open, State(m, "Virenschutz", "Alpina Versicherung"));
    }

    [Fact]
    public async Task Leser_darf_ansehen_aber_nicht_entscheiden()
    {
        var a = _app.Admin();
        await App(a, "Virenschutz", "Musterbank AG", "8.5.0");
        var alpina = await App(a, "Virenschutz", "Alpina Versicherung", "8.4.2");
        var reader = _app.As("leser1", "Leser");
        (await reader.GetAsync("/api/apps/matrix")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync("/api/apps/target", new { name = "Virenschutz", version = "9" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync($"/api/apps/{alpina}/rollout", new { action = "skip", reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync($"/api/apps/{alpina}/hold", new { until = Day(3), reason = "x" })).StatusCode);
    }
}
