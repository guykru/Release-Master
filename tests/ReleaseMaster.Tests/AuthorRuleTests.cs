using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ReleaseMaster.Tests;

/// <summary>Einstellbare Regel «Wer mitgeschrieben hat, darf nicht freigeben». Eigene App, weil die Regel global gilt.</summary>
public sealed class AuthorRuleTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static async Task<long> Id(HttpResponseMessage r)
    {
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
    }

    private static object Complete(string title) => new
    {
        category = "Sicherheit", title, description = "Alte Protokolle aus", reference = "CHG-1", owner = "S. Brunner",
        testEvidence = "Protokoll", rollback = "Getestet", impactLevel = "Hoch", downtime = "Keine",
        textBusiness = "Sicherere Verbindungen.", textMgmt = "Sicherheit auf aktuellem Stand.",
    };

    private async Task<string> Rule() =>
        (await app.Admin().GetFromJsonAsync<JsonElement>("/api/settings/author-rule")).GetProperty("value").GetString()!;

    /// <summary>Release mit einem Eintrag, den «chef» geschrieben und ein anderer Prüfer freigegeben hat.</summary>
    private async Task<long> ReleaseByChef(HttpClient chef, string name)
    {
        var pruefer = app.As("regel-pruefer", "Prüfer");
        var rid = await Id(await chef.PostAsJsonAsync("/api/releases", new { name, planned = "2026-12-19" }));
        var eid = await Id(await chef.PostAsJsonAsync($"/api/releases/{rid}/entries", Complete(name)));
        await chef.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" });
        Assert.Equal(HttpStatusCode.OK, (await pruefer.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben" })).StatusCode);
        return rid;
    }

    [Fact]
    public async Task Regel_ist_streng_und_nur_Administratoren_aendern_sie_mit_Audit()
    {
        var admin = app.Admin();
        Assert.Equal("Streng", await Rule());
        var freigeber = app.As("regel-freigeber", "Freigeber");
        Assert.Equal(HttpStatusCode.Forbidden, (await freigeber.PutAsJsonAsync("/api/settings/author-rule", new { value = "Aus" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await freigeber.GetAsync("/api/settings/author-rule")).StatusCode);
        // Nicht über den allgemeinen Einstellungs-Endpunkt umgehbar.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Approval:AuthorRule"] = "Aus" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/settings/author-rule", new { value = "Locker" })).StatusCode);

        // Allein-Administrator: gilt sofort.
        var r = await admin.PutAsJsonAsync("/api/settings/author-rule", new { value = "Mit Begründung" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.False((await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pending").GetBoolean());
        Assert.Equal("Mit Begründung", await Rule());
        var audit = await admin.GetStringAsync("/api/audit");
        Assert.Contains("Streng → Mit Begründung", audit);

        // Mit Begründung: ohne Grund gesperrt, mit Grund erlaubt und im Siegel vermerkt.
        var chef = app.As("regel-chef", "Autor", "Freigeber");
        var rid = await ReleaseByChef(chef, "Mit Grund");
        var no = await chef.PostAsJsonAsync($"/api/releases/{rid}/approve", new { reason = "" });
        Assert.Equal(HttpStatusCode.Forbidden, no.StatusCode);
        Assert.Contains("Begründung", await no.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await chef.PostAsJsonAsync($"/api/releases/{rid}/approve", new { reason = "kurz" })).StatusCode);
        var ok = await chef.PostAsJsonAsync($"/api/releases/{rid}/approve", new { reason = "Stellvertretung ist in den Ferien" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var sid = (await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        var html = await chef.GetStringAsync($"/api/archive/{sid}/html");
        Assert.Contains("Ausnahme vom Vier-Augen-Prinzip", html);
        Assert.Contains("Stellvertretung ist in den Ferien", html);
        Assert.True((await chef.GetFromJsonAsync<JsonElement>($"/api/archive/{sid}/verify")).GetProperty("ok").GetBoolean());
        Assert.Contains("Vier-Augen-Ausnahme", await admin.GetStringAsync("/api/audit"));

        // Auch auf dem Board: eigener Eintrag nur mit Begründung.
        var ap = app.As("regel-autorpruefer", "Autor", "Prüfer");
        var rid2 = await Id(await ap.PostAsJsonAsync("/api/releases", new { name = "Board" }));
        var eid = await Id(await ap.PostAsJsonAsync($"/api/releases/{rid2}/entries", Complete("Board")));
        await ap.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" });
        Assert.Equal(HttpStatusCode.Forbidden, (await ap.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ap.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben", reason = "Notfall-Patch, Prüfer krank" })).StatusCode);

        // Aus: ohne Begründung erlaubt, im Siegel trotzdem vermerkt.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/settings/author-rule", new { value = "Aus" })).StatusCode);
        var rid3 = await ReleaseByChef(chef, "Ohne Regel");
        var ok3 = await chef.PostAsync($"/api/releases/{rid3}/approve", null);
        Assert.Equal(HttpStatusCode.OK, ok3.StatusCode);
        var sid3 = (await ok3.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        Assert.Contains("Regel ausgeschaltet", await chef.GetStringAsync($"/api/archive/{sid3}/html"));

        // Release-Daten zeigen der Oberfläche die geltende Regel.
        var rel = await chef.GetFromJsonAsync<JsonElement>($"/api/releases/{rid3}");
        Assert.Equal("Aus", rel.GetProperty("authorRule").GetString());
    }
}

public sealed class AuthorRuleTwoAdminTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Lockern_braucht_zweiten_Administrator_verschaerfen_gilt_sofort()
    {
        var admin = app.Admin();
        var admin2 = app.As("zweit-admin", "Administrator");
        var r = await admin.PutAsJsonAsync("/api/settings/author-rule", new { value = "Aus" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.True((await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pending").GetBoolean());
        var s = await admin.GetFromJsonAsync<JsonElement>("/api/settings/author-rule");
        Assert.Equal("Streng", s.GetProperty("value").GetString());
        Assert.Equal("Aus", s.GetProperty("pending").GetString());
        Assert.Equal("admin", s.GetProperty("pendingBy").GetString());

        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsync("/api/settings/author-rule/confirm", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin2.PostAsync("/api/settings/author-rule/confirm", null)).StatusCode);
        s = await admin.GetFromJsonAsync<JsonElement>("/api/settings/author-rule");
        Assert.Equal("Aus", s.GetProperty("value").GetString());
        Assert.Equal("", s.GetProperty("pending").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await admin2.PostAsync("/api/settings/author-rule/confirm", null)).StatusCode);

        var t = await admin2.PutAsJsonAsync("/api/settings/author-rule", new { value = "Streng" });
        Assert.False((await t.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pending").GetBoolean());
        Assert.Equal("Streng", (await admin.GetFromJsonAsync<JsonElement>("/api/settings/author-rule")).GetProperty("value").GetString());
        Assert.Contains("bestätigt", await admin.GetStringAsync("/api/audit"));
    }
}
