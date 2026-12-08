using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ReleaseMaster.Tests;

public sealed class LiveTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    private static object Plan => new
    {
        steps = new object[]
        {
            new { time = "06:00", title = "Wartungsseite an", who = "IT-Betrieb" },
            new { time = "06:30", title = "Version verteilen", who = "Applikationsbetrieb" },
            new { time = "07:45", title = "Datenmigration", who = "Applikationsbetrieb", ponr = true },
            new { time = "09:00", title = "Wartungsseite aus", who = "Leitung" },
        },
    };

    private static async Task<JsonElement> Live(HttpClient c, long rid) => await c.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/live");

    [Fact]
    public async Task Ablauf_der_Reihe_nach_bis_abgeschlossen()
    {
        var (rid, approver) = await Flow.SealedRelease(_app, "Live 1");
        var admin = _app.Admin();
        Assert.Equal(HttpStatusCode.Conflict, (await approver.PostAsync($"/api/releases/{rid}/live/start", null)).StatusCode); // ohne Ablauf
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/releases/{rid}/live/steps", new { steps = new[] { new { time = "6 Uhr", title = "x", who = "" } } })).StatusCode);
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/live/steps", Plan)).EnsureSuccessStatusCode();
        (await approver.PostAsync($"/api/releases/{rid}/live/start", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync($"/api/releases/{rid}/live/steps", Plan)).StatusCode); // läuft: gesperrt

        var steps = (await Live(admin, rid)).GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("id").GetInt64()).ToArray();
        Assert.Equal(HttpStatusCode.Conflict, (await approver.PostAsync($"/api/releases/{rid}/live/steps/{steps[1]}/done", null)).StatusCode); // Reihenfolge
        foreach (var s in steps) (await approver.PostAsync($"/api/releases/{rid}/live/steps/{s}/done", null)).EnsureSuccessStatusCode();
        var live = await Live(admin, rid);
        Assert.Equal("Abgeschlossen", live.GetProperty("live").GetProperty("live").GetString());
        Assert.True(live.GetProperty("pastPonr").GetBoolean());
        Assert.Equal("Nachbetrachtung", (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/cockpit")).GetProperty("stage").GetString());
        Assert.Contains("Go-Live abgeschlossen", await admin.GetStringAsync("/api/audit"));
    }

    [Fact]
    public async Task Rollback_mit_Grund_und_Status_fuer_Empfaenger()
    {
        var (rid, approver) = await Flow.SealedRelease(_app, "Live 2");
        var admin = _app.Admin();
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/live/steps", Plan)).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/live/hypercare", new { until = "2026-12-24", contact = "S. Brunner, 044 000 00 00" })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync($"/api/releases/{rid}/recipients", new { name = "Fach", email = "fach@firma.example", audience = "fach" })).EnsureSuccessStatusCode();
        var links = (await admin.PostAsync($"/api/releases/{rid}/send", null)).Content.ReadFromJsonAsync<JsonElement>().Result.GetProperty("links");
        var token = links[0].GetProperty("url").GetString()!.Split('#')[1];
        var anon = _app.CreateClient();
        anon.DefaultRequestHeaders.Add("X-Access-Token", token);
        var before = await anon.GetFromJsonAsync<JsonElement>("/api/public/recipient");
        Assert.Equal(JsonValueKind.Null, before.GetProperty("live").ValueKind);

        Assert.Equal(HttpStatusCode.Conflict, (await approver.PostAsJsonAsync($"/api/releases/{rid}/live/rollback", new { reason = "Datenbank antwortet nicht" })).StatusCode); // läuft nicht
        (await approver.PostAsync($"/api/releases/{rid}/live/start", null)).EnsureSuccessStatusCode();
        Assert.Equal("Wartung läuft", (await anon.GetFromJsonAsync<JsonElement>("/api/public/recipient")).GetProperty("live").GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await approver.PostAsJsonAsync($"/api/releases/{rid}/live/rollback", new { reason = "" })).StatusCode);
        (await approver.PostAsJsonAsync($"/api/releases/{rid}/live/rollback", new { reason = "Datenbank antwortet nicht" })).EnsureSuccessStatusCode();
        var pub = (await anon.GetFromJsonAsync<JsonElement>("/api/public/recipient")).GetProperty("live");
        Assert.Equal("Einführung verschoben", pub.GetProperty("title").GetString());
        Assert.Equal("S. Brunner, 044 000 00 00", pub.GetProperty("hypercareContact").GetString());
        Assert.Contains("Rollback ausgelöst", await admin.GetStringAsync("/api/audit"));

        // Neuer Termin: der Go-Live beginnt von vorn.
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/planned", new { planned = "2027-01-09" })).EnsureSuccessStatusCode();
        var live = await Live(admin, rid);
        Assert.Equal("", live.GetProperty("live").GetProperty("live").GetString());
        Assert.All(live.GetProperty("steps").EnumerateArray(), s => Assert.Equal("", s.GetProperty("doneAt").GetString()));
    }

    [Fact]
    public async Task Leser_darf_nicht_und_Vorlage_aus_frueherem_Release()
    {
        var (rid, _) = await Flow.SealedRelease(_app, "Live 3");
        var admin = _app.Admin();
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/live/steps", Plan)).EnsureSuccessStatusCode();
        var next = await Flow.Release(admin, "Live 4", "2027-02-20");
        var t = (await Live(admin, next)).GetProperty("template");
        Assert.Equal(rid, t.GetProperty("id").GetInt64());
        (await admin.PostAsJsonAsync($"/api/releases/{next}/live/copy", new { from = rid })).EnsureSuccessStatusCode();
        Assert.Equal(4, (await Live(admin, next)).GetProperty("steps").GetArrayLength());

        var leser = _app.As("leser", "Leser");
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.GetAsync($"/api/releases/{rid}/live")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.PostAsync($"/api/releases/{rid}/live/start", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.PostAsJsonAsync($"/api/releases/{rid}/live/rollback", new { reason = "egal warum" })).StatusCode);
    }
}
