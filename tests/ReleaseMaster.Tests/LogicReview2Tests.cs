using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Api;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Achte Prüfung (Logik, 12.12.2026): Versionsübernahme und Rollback, gelöschte Releases, Vergleich mit dem
/// Vorgänger, Jira-Projekte im Import, ServiceNow-Nummern mit mehr Stellen, Datum in der Kundenansicht.</summary>
public sealed class LogicReview2Tests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    private static SourceTable T(string name, string[] header, params string[][] rows) =>
        new(name, header, rows.ToList(), Enumerable.Range(2, rows.Length).ToArray(), []);

    private async Task<(long Rid, HttpClient Approver, long Kern)> Taken(string name)
    {
        var (rid, approver) = await Flow.SealedRelease(_app, name);
        var kern = await Flow.Id(await _app.Admin().PostAsJsonAsync("/api/apps", new { name = "Kernbank", customer = "Musterbank AG", version = "24.4" }));
        _app.Sql($"INSERT INTO release_apps(release_id, app_id) VALUES({rid},{kern})");
        _app.Sql($"INSERT INTO app_rollouts(app_id, version, state, release_id) VALUES({kern}, '24.10', 'eingeplant', {rid})");
        return (rid, approver, kern);
    }

    [Fact]
    public async Task Zurueckgerollt_setzt_uebernommene_Versionen_zurueck()
    {
        var (rid, approver, kern) = await Taken("Mai");
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        (await approver.PostAsJsonAsync($"/api/releases/{rid}/versions", new { items = new[] { new { appId = kern, version = "24.10" } } })).EnsureSuccessStatusCode();

        // Mit Versionsverlauf (Schema 18): «Zurückgerollt» holt den Stand davor zurück.
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Zurückgerollt", issues = "Rollback am Folgetag." })).EnsureSuccessStatusCode();
        Assert.Equal("24.4", (await approver.GetFromJsonAsync<JsonElement>($"/api/apps/{kern}")).GetProperty("version").GetString());
    }

    [Fact]
    public async Task Zurueckgerollt_ohne_Versionsverlauf_verlangt_Korrektur()
    {
        // Ohne Verlauf (Übernahme vor Schema 18): zuerst in der Applikationsliste korrigieren.
        var (rid2, approver2) = await Flow.SealedRelease(_app, "Juni alt");
        var crm = await Flow.Id(await _app.Admin().PostAsJsonAsync("/api/apps", new { name = "CRM", customer = "Musterbank AG", version = "7.2" }));
        _app.Sql($"UPDATE applications SET version_release_id={rid2}, version_from='Release «Juni alt»' WHERE id={crm}");
        var res = await approver2.PutAsJsonAsync($"/api/releases/{rid2}/review", new { result = "Zurückgerollt", issues = "Rollback am Folgetag." });
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Contains("CRM (Musterbank AG)", await res.Content.ReadAsStringAsync());
        (await _app.Admin().PutAsJsonAsync($"/api/apps/{crm}", new { name = "CRM", customer = "Musterbank AG", version = "7.1" })).EnsureSuccessStatusCode();
        (await approver2.PutAsJsonAsync($"/api/releases/{rid2}/review", new { result = "Zurückgerollt", issues = "Rollback am Folgetag." })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Nach_Rollback_der_Einfuehrung_keine_Uebernahme()
    {
        var (rid, approver, kern) = await Taken("Juni");
        (await _app.Admin().PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Apps:VersionsAuto"] = "an" })).EnsureSuccessStatusCode();
        _app.Sql($"UPDATE releases SET live_state='{LiveApi.RolledBack}' WHERE id={rid}");
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Mit Problemen", issues = "Abgebrochen." })).EnsureSuccessStatusCode();
        Assert.Equal("24.4", (await approver.GetFromJsonAsync<JsonElement>($"/api/apps/{kern}")).GetProperty("version").GetString());
        Assert.False((await approver.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/versions")).GetProperty("ready").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await approver.PostAsJsonAsync($"/api/releases/{rid}/versions", new { items = new[] { new { appId = kern, version = "24.10" } } })).StatusCode);
    }

    [Fact]
    public async Task Geloeschtes_Release_hinterlaesst_keinen_toten_Verweis()
    {
        var admin = _app.Admin();
        var rid = await Flow.Release(admin, "Entwurf X");
        var app = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "CRM", customer = "Musterbank AG", version = "7.1" }));
        _app.Sql($"UPDATE applications SET version_release_id={rid}, version_from='Release «Entwurf X»' WHERE id={app}");
        (await admin.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/releases/{rid}") { Content = JsonContent.Create(new { confirm = "Entwurf X" }) })).EnsureSuccessStatusCode();
        var a = await admin.GetFromJsonAsync<JsonElement>($"/api/apps/{app}");
        Assert.Equal(0, a.GetProperty("versionReleaseId").GetInt64());
        Assert.Equal("Release «Entwurf X»", a.GetProperty("versionFrom").GetString());
    }

    [Fact]
    public async Task Vergleich_mit_Vorgaenger_nimmt_kein_spaeteres_Release()
    {
        var (later, _) = await Flow.SealedRelease(_app, "Februar");
        _app.Sql($"UPDATE releases SET planned='2027-02-20' WHERE id={later}");
        var admin = _app.Admin();
        var rid = await Flow.Release(admin, "Januar", "2027-01-20");
        await Flow.Entry(admin, rid);
        var diff = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/diff?base=previous");
        Assert.Equal("", diff.GetProperty("baseLabel").GetString());

        // Umgekehrt ist das frühere Release die Grundlage.
        _app.Sql($"UPDATE releases SET planned='2026-11-20' WHERE id={later}");
        diff = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/diff?base=previous");
        Assert.StartsWith("Februar", diff.GetProperty("baseLabel").GetString());
    }

    [Fact]
    public void Jira_Export_mit_mehreren_Projekten_wird_abgelehnt()
    {
        var jira = ItsmTools.Get(ItsmTools.Jira);
        var table = T("Jira", ["Summary", "Issue key", "Issue Type", "Status"],
            ["Zertifikat", "ITSM-12", "Change", "Awaiting implementation"],
            ["Firewall", "OPS-12", "Change", "Planning"]);
        var x = Assert.Throws<ImportException>(() => HeatImport.ReadAny([table], null, new HeatReadInfo(), "Jira.csv", jira));
        Assert.Contains("ITSM, OPS", x.Message);
    }

    [Fact]
    public void ServiceNow_fragt_auch_laengere_Nummern()
    {
        var keys = ServiceNowClient.Keys("30001").ToList();
        Assert.Contains("CHG0030001", keys);
        Assert.Contains("CHG00030001", keys);
        Assert.Equal(["CHG1234567890"], ServiceNowClient.Keys("1234567890"));
        Assert.Equal("30001", ServiceNowClient.Parse("""{"result":[{"number":"CHG00030001","state":"Scheduled"}]}""").Single().Number);
    }

    [Fact]
    public void Kundenansicht_Datum_in_Ortszeit()
    {
        const string iso = "2026-12-12T23:30:00.0000000Z";
        // Ortszeit heisst die Zeitzone aus den Einstellungen (Zürich), nicht die des Servers: 23:30 UTC ist dort schon der 13.
        Assert.Equal("2026-12-13", CustomerViewApi.LocalDay(iso));
        Assert.Equal("", CustomerViewApi.LocalDay(""));
    }
}
