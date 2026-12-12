using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ReleaseMaster.Tests;

/// <summary>Versionen nach dem Release in die Applikationsliste übernehmen, mit «Zuletzt aktualisiert in» (Schema 17).</summary>
public sealed class VersionTakeoverTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        if (!r.IsSuccessStatusCode) throw new Exception($"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>Freigegebenes Release mit zwei verknüpften Applikationen; für «Kernbank» ist Version 24.10 eingeplant.</summary>
    private async Task<(long Rid, HttpClient Approver, long Kern, long Crm)> Setup(string name)
    {
        var admin = _app.Admin();
        var (rid, approver) = await Flow.SealedRelease(_app, name);
        var kern = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "Kernbank", customer = "Musterbank AG", version = "24.4" }));
        var crm = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "CRM", customer = "Musterbank AG", version = "7.1" }));
        // Verknüpfung und Einplanung wie vor dem Go (danach würde eine neue Verknüpfung das Release wieder öffnen).
        _app.Sql($"INSERT INTO release_apps(release_id, app_id) VALUES({rid},{kern})");
        _app.Sql($"INSERT INTO release_apps(release_id, app_id) VALUES({rid},{crm})");
        _app.Sql($"INSERT INTO app_rollouts(app_id, version, state, release_id) VALUES({kern}, '24.10', 'eingeplant', {rid})");
        return (rid, approver, kern, crm);
    }

    private static JsonElement Row(JsonElement v, long appId) => v.GetProperty("rows").EnumerateArray().Single(x => x.GetProperty("appId").GetInt64() == appId);

    [Fact]
    public async Task Nach_der_Nachbetrachtung_werden_Versionen_mit_Release_uebernommen()
    {
        var (rid, approver, kern, crm) = await Setup("Mai");
        // Vor der Nachbetrachtung: noch keine Übernahme.
        var v = await approver.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/versions");
        Assert.False(v.GetProperty("ready").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await approver.PostAsJsonAsync($"/api/releases/{rid}/versions", new { items = new[] { new { appId = kern, version = "24.10" } } })).StatusCode);

        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        v = await approver.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/versions");
        Assert.True(v.GetProperty("ready").GetBoolean());
        Assert.Equal("24.10", Row(v, kern).GetProperty("to").GetString());
        Assert.True(Row(v, kern).GetProperty("known").GetBoolean());
        Assert.False(Row(v, crm).GetProperty("known").GetBoolean());

        // Auch nach dem Archivieren lässt sich die Applikationsliste noch nachführen.
        (await approver.PostAsync($"/api/releases/{rid}/archive", null)).EnsureSuccessStatusCode();
        var res = await Json(await approver.PostAsJsonAsync($"/api/releases/{rid}/versions",
            new { items = new[] { new { appId = kern, version = "24.10" }, new { appId = crm, version = "7.2" } } }));
        Assert.Equal(2, res.GetProperty("changed").GetInt32());

        var app = await approver.GetFromJsonAsync<JsonElement>($"/api/apps/{kern}");
        Assert.Equal("24.10", app.GetProperty("version").GetString());
        Assert.Equal("Release «Mai»", app.GetProperty("versionFrom").GetString());
        Assert.Equal(rid, app.GetProperty("versionReleaseId").GetInt64());
        Assert.NotEqual("", app.GetProperty("versionAt").GetString());
        Assert.Equal("7.2", (await approver.GetFromJsonAsync<JsonElement>($"/api/apps/{crm}")).GetProperty("version").GetString());

        // Nur einmal; danach zeigt die Karte, wer es erledigt hat.
        Assert.Equal(HttpStatusCode.Conflict, (await approver.PostAsJsonAsync($"/api/releases/{rid}/versions", new { items = Array.Empty<object>() })).StatusCode);
        v = await approver.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/versions");
        Assert.Equal("freigeber", v.GetProperty("doneBy").GetString());
        var audit = await _app.Admin().GetFromJsonAsync<JsonElement>("/api/audit");
        Assert.Contains(audit.EnumerateArray(), x => x.GetProperty("action").GetString() == "Versionen übernommen"
            && x.GetProperty("detail").GetString()!.Contains("Kernbank (Musterbank AG): 24.4 → 24.10"));
    }

    [Fact]
    public async Task Version_von_Hand_geaendert_loest_den_Bezug_zum_Release()
    {
        var (rid, approver, kern, _) = await Setup("Juni");
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        await Json(await approver.PostAsJsonAsync($"/api/releases/{rid}/versions", new { items = new[] { new { appId = kern, version = "24.10" } } }));
        var admin = _app.Admin();
        (await admin.PutAsJsonAsync($"/api/apps/{kern}", new { name = "Kernbank", customer = "Musterbank AG", version = "24.11" })).EnsureSuccessStatusCode();
        var app = await admin.GetFromJsonAsync<JsonElement>($"/api/apps/{kern}");
        Assert.Equal("Von Hand", app.GetProperty("versionFrom").GetString());
        Assert.Equal(0, app.GetProperty("versionReleaseId").GetInt64());
    }

    [Fact]
    public async Task Nach_Rollback_keine_Uebernahme_und_nur_Applikationen_des_Release()
    {
        var (rid, approver, kern, _) = await Setup("Juli");
        var fremd = await Flow.Id(await _app.Admin().PostAsJsonAsync("/api/apps", new { name = "Fremd", customer = "Musterbank AG", version = "1" }));
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Zurückgerollt", issues = "Migration fehlgeschlagen." })).EnsureSuccessStatusCode();
        Assert.False((await approver.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/versions")).GetProperty("ready").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await approver.PostAsJsonAsync($"/api/releases/{rid}/versions", new { items = new[] { new { appId = kern, version = "24.10" } } })).StatusCode);

        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Mit Problemen", issues = "Zweiter Anlauf mit Verzögerung." })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await approver.PostAsJsonAsync($"/api/releases/{rid}/versions", new { items = new[] { new { appId = fremd, version = "2" } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await approver.PostAsJsonAsync($"/api/releases/{rid}/versions", new { items = new[] { new { appId = kern, version = " " } } })).StatusCode);
        var leser = _app.As("leser", "Leser");
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.PostAsJsonAsync($"/api/releases/{rid}/versions", new { items = new[] { new { appId = kern, version = "24.10" } } })).StatusCode);
        Assert.Equal("24.4", (await approver.GetFromJsonAsync<JsonElement>($"/api/apps/{kern}")).GetProperty("version").GetString());
        Assert.Equal("1", (await approver.GetFromJsonAsync<JsonElement>($"/api/apps/{fremd}")).GetProperty("version").GetString());
    }

    [Fact]
    public async Task Automatisch_uebernehmen_wenn_eingeschaltet()
    {
        var (rid, approver, kern, crm) = await Setup("August");
        (await _app.Admin().PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Apps:VersionsAuto"] = "an" })).EnsureSuccessStatusCode();
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        var app = await approver.GetFromJsonAsync<JsonElement>($"/api/apps/{kern}");
        Assert.Equal("24.10", app.GetProperty("version").GetString());
        Assert.Equal("Release «August»", app.GetProperty("versionFrom").GetString());
        // Ohne bekannte Version bleibt die Applikation unverändert.
        Assert.Equal("7.1", (await approver.GetFromJsonAsync<JsonElement>($"/api/apps/{crm}")).GetProperty("version").GetString());
        // CRM hat keine bekannte Version: die Übernahme bleibt offen, das Cockpit fragt nach dem Rest.
        Assert.Equal("", (await approver.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/versions")).GetProperty("doneAt").GetString());
        Assert.Contains((await _app.Admin().GetFromJsonAsync<JsonElement>("/api/audit")).EnumerateArray(),
            x => x.GetProperty("action").GetString() == "Versionen automatisch übernommen");
        Assert.Equal(HttpStatusCode.BadRequest, (await _app.Admin().PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Apps:VersionsAuto"] = "ja" })).StatusCode);
    }
}
