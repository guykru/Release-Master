using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Api;

namespace ReleaseMaster.Tests;

/// <summary>Neue Version schon beim Verknüpfen festhalten, nach der Nachbetrachtung zurückschreiben, bei Rollback zurücksetzen (Schema 18).</summary>
public sealed class VersionPlanTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        if (!r.IsSuccessStatusCode) throw new Exception($"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<JsonElement> AppOf(HttpClient c, long id) => await c.GetFromJsonAsync<JsonElement>($"/api/apps/{id}");

    /// <summary>Release mit Kernbank (neu 24.10) und CRM (ohne neue Version), verknüpft vor dem Go, dann freigegeben.</summary>
    private async Task<(long Rid, HttpClient Approver, long Kern, long Crm)> Sealed(string name)
    {
        var admin = _app.Admin();
        var (rid, approver) = await Flow.ReadyRelease(_app, name);
        var kern = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "Kernbank", customer = "Musterbank AG", version = "24.4" }));
        var crm = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "CRM", customer = "Musterbank AG", version = "7.1" }));
        var added = await Json(await admin.PostAsJsonAsync($"/api/releases/{rid}/apps/add",
            new { appIds = new[] { kern, crm }, versions = new[] { new { appId = kern, version = " 24.10 " }, new { appId = crm, version = "" } } }));
        Assert.Equal(2, added.GetProperty("added").GetInt32());
        var r = await approver.PostAsync($"/api/releases/{rid}/approve", null);
        if (!r.IsSuccessStatusCode) throw new Exception(await r.Content.ReadAsStringAsync());
        return (rid, approver, kern, crm);
    }

    [Fact]
    public async Task Festgehaltene_Version_steht_in_Notes_und_wird_nach_der_Nachbetrachtung_zurueckgeschrieben()
    {
        var (rid, approver, kern, crm) = await Sealed("Mai");
        var linked = await approver.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/apps");
        Assert.Equal("24.10", linked.EnumerateArray().Single(a => a.GetProperty("id").GetInt64() == kern).GetProperty("newVersion").GetString());

        // Mitversiegelt: die Release Notes zeigen die neue Version.
        var notes = await approver.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/notes");
        Assert.False(notes.GetProperty("draft").GetBoolean());
        Assert.Equal("24.10", notes.GetProperty("apps").EnumerateArray().Single(a => a.GetProperty("name").GetString() == "Kernbank").GetProperty("newVersion").GetString());

        // Ohne Einstellung «automatisch»: festgehaltene Versionen werden trotzdem ohne Rückfrage übernommen.
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        var app = await AppOf(approver, kern);
        Assert.Equal("24.10", app.GetProperty("version").GetString());
        Assert.Equal("Release «Mai»", app.GetProperty("versionFrom").GetString());
        Assert.Equal("7.1", (await AppOf(approver, crm)).GetProperty("version").GetString());
        // CRM hat keine neue Version: die Karte fragt noch nach.
        var v = await approver.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/versions");
        Assert.Equal("", v.GetProperty("doneAt").GetString());
        var kr = v.GetProperty("rows").EnumerateArray().Single(x => x.GetProperty("appId").GetInt64() == kern);
        Assert.True(kr.GetProperty("current").GetBoolean());
        Assert.True(kr.GetProperty("explicit").GetBoolean());

        // Versionsverlauf: Erfassung und Übernahme aus dem Release.
        var hist = await approver.GetFromJsonAsync<JsonElement>($"/api/apps/{kern}/versions");
        var top = hist.EnumerateArray().First();
        Assert.Equal("24.4", top.GetProperty("from").GetString());
        Assert.Equal("24.10", top.GetProperty("to").GetString());
        Assert.Equal("Release «Mai»", top.GetProperty("source").GetString());
        Assert.Equal(rid, top.GetProperty("releaseId").GetInt64());
        Assert.Equal(2, hist.GetArrayLength());
    }

    [Fact]
    public async Task Rollback_in_der_Nachbetrachtung_setzt_zurueck_ausser_was_seither_geaendert_wurde()
    {
        var (rid, approver, kern, crm) = await Sealed("Juni");
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        await Json(await approver.PostAsJsonAsync($"/api/releases/{rid}/versions", new { items = new[] { new { appId = crm, version = "7.2" } } }));
        Assert.Equal("7.2", (await AppOf(approver, crm)).GetProperty("version").GetString());
        // CRM danach von Hand weiter: diese Änderung bleibt.
        var admin = _app.Admin();
        (await admin.PutAsJsonAsync($"/api/apps/{crm}", new { name = "CRM", customer = "Musterbank AG", version = "7.3" })).EnsureSuccessStatusCode();

        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Zurückgerollt", issues = "Abbruch nach Fehlern." })).EnsureSuccessStatusCode();
        var app = await AppOf(approver, kern);
        Assert.Equal("24.4", app.GetProperty("version").GetString());
        Assert.Equal("Von Hand", app.GetProperty("versionFrom").GetString());
        Assert.Equal(0, app.GetProperty("versionReleaseId").GetInt64());
        Assert.Equal("7.3", (await AppOf(approver, crm)).GetProperty("version").GetString());
        Assert.Equal("", (await approver.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/versions")).GetProperty("doneAt").GetString());
        var audit = await admin.GetFromJsonAsync<JsonElement>("/api/audit");
        Assert.Contains(audit.EnumerateArray(), x => x.GetProperty("action").GetString() == "Versionen zurückgesetzt"
            && x.GetProperty("detail").GetString()!.Contains("Kernbank (Musterbank AG): 24.10 → 24.4"));
        Assert.StartsWith("Zurückgesetzt", (await admin.GetFromJsonAsync<JsonElement>($"/api/apps/{kern}/versions")).EnumerateArray().First().GetProperty("source").GetString());
    }

    [Fact]
    public async Task Rollback_des_Go_Live_setzt_uebernommene_Versionen_zurueck()
    {
        var (rid, approver, kern, _) = await Sealed("Juli");
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        Assert.Equal("24.10", (await AppOf(approver, kern)).GetProperty("version").GetString());
        _app.Sql($"UPDATE releases SET live_state='{LiveApi.Running}' WHERE id={rid}");
        (await approver.PostAsJsonAsync($"/api/releases/{rid}/live/rollback", new { reason = "Datenbank-Migration fehlgeschlagen" })).EnsureSuccessStatusCode();
        Assert.Equal("24.4", (await AppOf(approver, kern)).GetProperty("version").GetString());
    }

    [Fact]
    public async Task Neue_Version_aendern_oeffnet_das_freigegebene_Release_wieder()
    {
        var (rid, approver, kern, crm) = await Sealed("August");
        var admin = _app.Admin();
        // Gleiche Version: keine Änderung, Release bleibt freigegeben.
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/apps/{kern}/version", new { version = "24.10" })).EnsureSuccessStatusCode();
        Assert.Equal("Freigegeben", (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}")).GetProperty("release").GetProperty("status").GetString());
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/apps/{crm}/version", new { version = "7.2" })).EnsureSuccessStatusCode();
        Assert.NotEqual("Freigegeben", (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}")).GetProperty("release").GetProperty("status").GetString());
        var linked = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/apps");
        Assert.Equal("7.2", linked.EnumerateArray().Single(a => a.GetProperty("id").GetInt64() == crm).GetProperty("newVersion").GetString());

        var fremd = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "Fremd", customer = "Musterbank AG" }));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/releases/{rid}/apps/{fremd}/version", new { version = "1" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/releases/{rid}/apps/{crm}/version", new { version = new string('9', 201) })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.As("leser", "Leser").PutAsJsonAsync($"/api/releases/{rid}/apps/{crm}/version", new { version = "8" })).StatusCode);
        // Verknüpfen im Cockpit nimmt die neue Version ebenfalls mit.
        var third = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "Portal", customer = "Musterbank AG", version = "3" }));
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/apps", new { appIds = new[] { kern, crm, fremd, third }, versions = new[] { new { appId = third, version = "4" } } })).EnsureSuccessStatusCode();
        linked = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/apps");
        Assert.Equal("4", linked.EnumerateArray().Single(a => a.GetProperty("id").GetInt64() == third).GetProperty("newVersion").GetString());
        Assert.Equal("", linked.EnumerateArray().Single(a => a.GetProperty("id").GetInt64() == fremd).GetProperty("newVersion").GetString());
    }
}
