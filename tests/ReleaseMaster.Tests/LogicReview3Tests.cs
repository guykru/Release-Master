using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Api;

namespace ReleaseMaster.Tests;

/// <summary>Logikprüfung 14.12.2026: neue Version beim Verknüpfen (Schema 18), Rückschreiben, Rollback, Einplanung.</summary>
public sealed class LogicReview3Tests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    private static string Day(int days) => AppClock.Now.AddDays(days).ToString("yyyy-MM-dd");

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        if (!r.IsSuccessStatusCode) throw new Exception($"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<string> VersionOf(long app) => (await _app.Admin().GetFromJsonAsync<JsonElement>($"/api/apps/{app}")).GetProperty("version").GetString()!;
    private string NewVersion(long rid, long app) => _app.Strings($"SELECT new_version FROM release_apps WHERE release_id={rid} AND app_id={app}").Single();

    /// <summary>Freigegebenes Release, Kernbank 24.4 mit festgehaltener neuer Version.</summary>
    private async Task<(long Rid, HttpClient Approver, long Kern)> Sealed(string name, string newVersion = "24.10")
    {
        var admin = _app.Admin();
        var (rid, approver) = await Flow.ReadyRelease(_app, name);
        var kern = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "Kernbank", customer = "Musterbank AG", version = "24.4" }));
        await Json(await admin.PostAsJsonAsync($"/api/releases/{rid}/apps/add", new { appIds = new[] { kern }, versions = new[] { new { appId = kern, version = newVersion } } }));
        (await approver.PostAsync($"/api/releases/{rid}/approve", null)).EnsureSuccessStatusCode();
        return (rid, approver, kern);
    }

    [Fact]
    public async Task Inzwischen_neuere_Version_wird_ohne_Rueckfrage_nicht_zurueckgestuft()
    {
        var (rid, approver, kern) = await Sealed("Mai");
        _app.Sql($"UPDATE applications SET version='24.11' WHERE id={kern}");
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        Assert.Equal("24.11", await VersionOf(kern));
        // Offen: eine Person entscheidet im Cockpit.
        Assert.Equal("", (await approver.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/versions")).GetProperty("doneAt").GetString());
    }

    [Fact]
    public async Task Erneutes_Speichern_der_Nachbetrachtung_ueberschreibt_Korrektur_nicht()
    {
        var admin = _app.Admin();
        var (rid, approver) = await Flow.ReadyRelease(_app, "Juni");
        var kern = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "Kernbank", customer = "Musterbank AG", version = "24.4" }));
        var crm = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "CRM", customer = "Musterbank AG", version = "7.1" }));
        await Json(await admin.PostAsJsonAsync($"/api/releases/{rid}/apps/add",
            new { appIds = new[] { kern, crm }, versions = new[] { new { appId = kern, version = "24.10" } } }));
        (await approver.PostAsync($"/api/releases/{rid}/approve", null)).EnsureSuccessStatusCode();
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        Assert.Equal("24.10", await VersionOf(kern));
        (await admin.PutAsJsonAsync($"/api/apps/{kern}", new { name = "Kernbank", customer = "Musterbank AG", version = "24.9" })).EnsureSuccessStatusCode();
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich", lesson = "Früher testen." })).EnsureSuccessStatusCode();
        Assert.Equal("24.9", await VersionOf(kern));
    }

    [Fact]
    public async Task Korrigierte_Version_nach_Uebernahme_laesst_sich_wieder_uebernehmen()
    {
        var (rid, approver, kern) = await Sealed("Juli");
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        Assert.NotEqual("", (await approver.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/versions")).GetProperty("doneAt").GetString());
        (await _app.Admin().PutAsJsonAsync($"/api/releases/{rid}/apps/{kern}/version", new { version = "24.10.1" })).EnsureSuccessStatusCode();
        Assert.Equal("", (await approver.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/versions")).GetProperty("doneAt").GetString());
        // Neues Go, Nachbetrachtung erneut: die Korrektur wird zurückgeschrieben.
        (await approver.PostAsync($"/api/releases/{rid}/approve", null)).EnsureSuccessStatusCode();
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        Assert.Equal("24.10.1", await VersionOf(kern));
    }

    [Fact]
    public async Task Rollback_setzt_vor_die_erste_Aenderung_des_Release_zurueck()
    {
        var (rid, approver, kern) = await Sealed("August");
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        (await _app.Admin().PutAsJsonAsync($"/api/releases/{rid}/apps/{kern}/version", new { version = "24.11" })).EnsureSuccessStatusCode();
        (await approver.PostAsync($"/api/releases/{rid}/approve", null)).EnsureSuccessStatusCode();
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        Assert.Equal("24.11", await VersionOf(kern));
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Zurückgerollt", issues = "Abbruch." })).EnsureSuccessStatusCode();
        var app = await _app.Admin().GetFromJsonAsync<JsonElement>($"/api/apps/{kern}");
        Assert.Equal("24.4", app.GetProperty("version").GetString());
        Assert.Equal(0, app.GetProperty("versionReleaseId").GetInt64());
    }

    [Fact]
    public async Task Go_Live_Rollback_nennt_Versionen_ohne_Verlauf_und_entfernt_Zielversion_aus_dem_Release()
    {
        var admin = _app.Admin();
        var (rid, approver, kern) = await Sealed("September", "25.0");
        var other = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "Kernbank", customer = "Alpina AG", version = "24.4" }));
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        Assert.Equal("25.0", await VersionOf(kern));
        Assert.Equal("25.0", _app.Strings("SELECT version FROM app_targets WHERE name='Kernbank'").SingleOrDefault());
        // Eine zweite Applikation, übernommen ohne Verlauf (wie vor Schema 18).
        _app.Sql($"UPDATE applications SET version='9', version_release_id={rid} WHERE id={other}");
        _app.Sql($"UPDATE releases SET live_state='{LiveApi.Running}' WHERE id={rid}");
        var res = await Json(await approver.PostAsJsonAsync($"/api/releases/{rid}/live/rollback", new { reason = "Migration fehlgeschlagen" }));
        Assert.Equal("Kernbank (Alpina AG)", Assert.Single(res.GetProperty("unknown").EnumerateArray()).GetString());
        Assert.Equal("24.4", await VersionOf(kern));
        Assert.Empty(_app.Strings("SELECT version FROM app_targets WHERE name='Kernbank'"));
        var audit = (await admin.GetFromJsonAsync<JsonElement>("/api/audit")).EnumerateArray().Select(x => x.GetProperty("action").GetString()).ToList();
        Assert.Contains("Versionen nicht zurückgesetzt", audit);
        Assert.Contains("Zielversion entfernt", audit);
    }

    [Fact]
    public async Task Einplanung_haelt_hoehere_Zielversion_fest_und_Auslassen_leert_sie()
    {
        var a = _app.Admin();
        var alpina = await Flow.Id(await a.PostAsJsonAsync("/api/apps", new { name = "Virenschutz", customer = "Alpina Versicherung", version = "8.4.2", status = "Aktiv" }));
        await Flow.Id(await a.PostAsJsonAsync("/api/apps", new { name = "Virenschutz", customer = "Musterbank AG", version = "8.6", status = "Aktiv" }));
        var r1 = await Flow.Release(a, "Alpina 1", planned: Day(10), customer: "Alpina Versicherung");
        (await a.PutAsJsonAsync("/api/apps/target", new { name = "Virenschutz", version = "8.5.0" })).EnsureSuccessStatusCode();
        await Json(await a.PostAsJsonAsync($"/api/apps/{alpina}/rollout", new { action = "take" }));
        Assert.Equal("8.5.0", NewVersion(r1, alpina));
        // Höheres Ziel eingeplant: die neue Version zieht nach.
        (await a.PutAsJsonAsync("/api/apps/target", new { name = "Virenschutz", version = "8.6" })).EnsureSuccessStatusCode();
        await Json(await a.PostAsJsonAsync($"/api/apps/{alpina}/rollout", new { action = "take" }));
        Assert.Equal("8.6", NewVersion(r1, alpina));
        // Eingeplante Zielversion ohne Einstellung «automatisch»: nicht ohne Rückfrage zurückschreiben.
        var v = await a.GetFromJsonAsync<JsonElement>($"/api/releases/{r1}/versions");
        Assert.False(v.GetProperty("rows").EnumerateArray().Single(x => x.GetProperty("appId").GetInt64() == alpina).GetProperty("explicit").GetBoolean());
        // Auslassen: die Version gehört nicht mehr zum Release.
        await Json(await a.PostAsJsonAsync($"/api/apps/{alpina}/rollout", new { action = "skip", reason = "Lizenz läuft aus" }));
        Assert.Equal("", NewVersion(r1, alpina));
        // Von Hand festgehaltene Version bleibt bei einer Einplanung stehen.
        _app.Sql($"UPDATE release_apps SET new_version='8.5.9' WHERE release_id={r1} AND app_id={alpina}");
        await Json(await a.PostAsJsonAsync($"/api/apps/{alpina}/rollout", new { action = "reset" }));
        await Json(await a.PostAsJsonAsync($"/api/apps/{alpina}/rollout", new { action = "take" }));
        Assert.Equal("8.5.9", NewVersion(r1, alpina));
    }
}
