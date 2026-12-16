using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Api;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Prüfung der ganzen App vom 15.12.2026: Applikation löschen, Arbeitsweise bestätigen, Rollenanträge, Inventar, Korrektur-Ankündigung.</summary>
public sealed class LogicReview4Tests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        if (!r.IsSuccessStatusCode) throw new Exception($"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private long UserId(string login) => _app.OpenDb().Query("SELECT id FROM users WHERE login=$a", r => r.GetInt64(0), login).Single();
    private string Col(string col, string login) => _app.Strings($"SELECT {col} FROM users WHERE login='{login}'").Single();

    [Fact]
    public async Task Applikation_in_freigegebenem_Release_laesst_sich_nicht_loeschen()
    {
        var admin = _app.Admin();
        var (rid, approver) = await Flow.ReadyRelease(_app, "Mai", AppClock.Now.AddDays(5).ToString("yyyy-MM-dd"));
        var kern = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "Kernbank", customer = "Musterbank AG", version = "24.4" }));
        var frei = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "CRM", customer = "Musterbank AG", version = "7.1" }));
        await Json(await admin.PostAsJsonAsync($"/api/releases/{rid}/apps/add", new { appIds = new[] { kern } }));

        // Im Entwurf geht es noch (die Verknüpfung fällt mit weg).
        var entwurf = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "Portal", customer = "Musterbank AG", version = "1.0" }));
        await Json(await admin.PostAsJsonAsync($"/api/releases/{rid}/apps/add", new { appIds = new[] { entwurf } }));
        (await admin.DeleteAsync($"/api/apps/{entwurf}")).EnsureSuccessStatusCode();

        (await approver.PostAsync($"/api/releases/{rid}/approve", null)).EnsureSuccessStatusCode();

        var r = await admin.DeleteAsync($"/api/apps/{kern}");
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Contains("«Mai»", await r.Content.ReadAsStringAsync());
        var many = await Json(await admin.PostAsJsonAsync("/api/apps/delete", new { appIds = new[] { kern, frei } }));
        Assert.Equal(1, many.GetProperty("deleted").GetInt32());
        Assert.Equal("Kernbank", many.GetProperty("blocked")[0].GetString());
        Assert.Single(_app.Strings($"SELECT 'x' FROM release_apps WHERE release_id={rid} AND app_id={kern}"));
        Assert.Equal("Freigegeben", _app.Strings($"SELECT status FROM releases WHERE id={rid}").Single());
    }

    [Fact]
    public async Task Arbeitsweise_bestaetigen_nur_mit_dem_angezeigten_Antrag()
    {
        var admin = _app.Admin();
        var zweiter = _app.As("admin2", "Administrator");
        await Json(await admin.PutAsJsonAsync("/api/settings/workflow", new { value = "Einfach" }));
        Assert.Equal(HttpStatusCode.Conflict, (await zweiter.PostAsync("/api/settings/workflow/confirm", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await zweiter.PostAsJsonAsync("/api/settings/workflow/confirm", new { value = "Voll" })).StatusCode);
        Assert.Equal("Voll", (await admin.GetFromJsonAsync<JsonElement>("/api/settings/workflow")).GetProperty("value").GetString());
        // Zurückgezogen: nichts mehr zu bestätigen.
        await Json(await admin.PutAsJsonAsync("/api/settings/workflow", new { value = "Voll" }));
        Assert.Equal(HttpStatusCode.Conflict, (await zweiter.PostAsJsonAsync("/api/settings/workflow/confirm", new { value = "Einfach" })).StatusCode);
        Assert.Equal("Voll", (await admin.GetFromJsonAsync<JsonElement>("/api/settings/workflow")).GetProperty("value").GetString());
    }

    [Fact]
    public async Task Benutzer_bearbeiten_laesst_wartenden_Rollenantrag_stehen()
    {
        var admin = _app.Admin();
        var zweiter = _app.As("admin2", "Administrator");
        _app.As("meier", "Leser");
        var uid = UserId("meier");
        await Json(await admin.PutAsJsonAsync($"/api/users/{uid}", new { roles = new[] { "Leser", "Freigeber" } }));
        Assert.Equal("Freigeber", Col("pending_roles", "meier"));

        // Nur die Mailadresse, ohne Rollen.
        await Json(await zweiter.PutAsJsonAsync($"/api/users/{uid}", new { email = "meier@example.org" }));
        Assert.Equal("Freigeber", Col("pending_roles", "meier"));
        Assert.Equal("admin", Col("pending_by", "meier"));
        // Wie die Oberfläche: Rollen samt wartender Rolle mitgeschickt. Der Antrag bleibt bei der Person, die ihn gestellt hat.
        await Json(await zweiter.PutAsJsonAsync($"/api/users/{uid}", new { display = "Meier", roles = new[] { "Leser", "Freigeber" } }));
        Assert.Equal("admin", Col("pending_by", "meier"));
        (await Flow.ConfirmUser(zweiter, uid)).EnsureSuccessStatusCode();
        Assert.Equal("Leser,Freigeber", Col("roles", "meier"));

        // Abwählen zieht einen Antrag weiterhin zurück.
        _app.As("keller", "Leser");
        var kid = UserId("keller");
        await Json(await admin.PutAsJsonAsync($"/api/users/{kid}", new { roles = new[] { "Leser", "Freigeber" } }));
        await Json(await admin.PutAsJsonAsync($"/api/users/{kid}", new { roles = new[] { "Leser" } }));
        Assert.Equal("", Col("pending_roles", "keller"));
    }

    [Fact]
    public async Task Bestaetigte_Rolle_bleibt_wenn_gleichzeitig_die_Administratorrolle_entzogen_wird()
    {
        var admin = _app.Admin();
        var dritter = _app.As("admin3", "Administrator");
        _app.As("xaver", "Leser", "Administrator");
        var uid = UserId("xaver");
        await Json(await admin.PutAsJsonAsync($"/api/users/{uid}", new { roles = new[] { "Leser", "Freigeber" } }));
        Assert.NotEqual("", Col("pending_change", "xaver"));
        Assert.Equal("Freigeber", Col("pending_roles", "xaver"));
        (await Flow.ConfirmUser(dritter, uid)).EnsureSuccessStatusCode();
        Assert.Equal("Leser,Freigeber", Col("roles", "xaver"));
        Assert.Equal("", Col("pending_change", "xaver"));
    }

    [Fact]
    public async Task Inventar_mit_derselben_neuen_Applikation_zweimal_legt_sie_einmal_an()
    {
        var a = _app.Admin();
        (await a.PostAsJsonAsync("/api/apps/inventory/commit", new
        {
            file = "inv.json", computer = "SRV-TEST-0001", customer = "Musterbank AG",
            news = new[] { new { name = "7-Zip", version = "24.08" }, new { name = "7-zip", version = "24.08" }, new { name = "Notepad++", version = "8.7" } },
        })).EnsureSuccessStatusCode();
        Assert.Equal(2, (await a.GetFromJsonAsync<JsonElement>("/api/apps")).GetArrayLength());
    }

    [Fact]
    public void Termin_verschoben_und_zurueck_bringt_nochmals_eine_Korrektur()
    {
        var today = new DateOnly(2026, 12, 8);
        SentAnnouncement S(string kind, string planned, int lead) => new(kind, planned, lead, "", 1);
        var sent = new List<SentAnnouncement> { S("T-7", "2026-12-14", 7), S(Announce.Correction, "2026-12-21", 14) };
        Assert.Equal(Announce.Correction, Announce.Due(today, "2026-12-14", [7], sent)?.Kind);
        sent.Add(S(Announce.Correction, "2026-12-14", 6));
        Assert.Null(Announce.Due(today, "2026-12-14", [7], sent));
        // Unverändert: Wer den neuen Termin schon kennt, bekommt die nächste reguläre Ankündigung.
        Assert.Equal("T-1", Announce.Due(new DateOnly(2026, 12, 13), "2026-12-14", [7, 1], sent)?.Kind);
    }

    [Fact]
    public void Nachgeholte_Wochenankuendigung_nennt_den_echten_Abstand()
    {
        var r = new ReleaseRow(1, "Mai", "Musterbank AG", "1", "Entwurf", "2026-12-12");
        string Intro(string kind, int? lead) => Announce.Text(kind, r, "", "", "fach", "L. Frei", [], lead).Body;
        Assert.Contains("In 4 Tagen führen wir", Intro("T-7", 4));
        Assert.Contains("In einer Woche führen wir", Intro("T-7", 7));
        Assert.Contains("Morgen führen wir", Intro("T-7", 1));
        Assert.Contains("In einer Woche führen wir", Intro("T-7", null));
        Assert.Contains("Termin für «Mai» hat sich geändert", Intro(Announce.Correction, 4));
    }

    [Fact]
    public async Task Soll_Ist_nimmt_die_neue_Version_aus_der_Verknuepfung()
    {
        var admin = _app.Admin();
        var rid = await Flow.Release(admin, "Juni", AppClock.Now.AddDays(-1).ToString("yyyy-MM-dd"));
        var kern = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "Kernbank", customer = "Musterbank AG", version = "24.4" }));
        await Json(await admin.PostAsJsonAsync($"/api/releases/{rid}/apps/add", new { appIds = new[] { kern }, versions = new[] { new { appId = kern, version = "24.10" } } }));
        var row = Verify.Compute(_app.OpenDb(), rid).Rows.Single(x => x.Name == "Kernbank");
        Assert.Equal("24.10", row.Soll);
    }
}
