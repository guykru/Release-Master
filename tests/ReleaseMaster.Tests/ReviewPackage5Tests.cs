using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ReleaseMaster.Api;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Dritte Prüfung, zweites Paket: Nachweis-Paket, Vier-Augen bei gesperrten Konten, Archiv-Sperre, Applikationen nach dem Go, Vorankündigung.</summary>
public sealed class ReviewPackage5Tests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Nachweis_Paket_nur_mit_Audit_Recht()
    {
        var (rid, approver) = await Flow.SealedRelease(_app, "Nachweis");
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.As("leser", "Leser").GetAsync($"/api/releases/{rid}/evidence")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.As("autor2", "Autor").GetAsync($"/api/releases/{rid}/evidence")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await approver.GetAsync($"/api/releases/{rid}/evidence")).StatusCode);
    }

    [Fact]
    public async Task Gesperrtes_Admin_Konto_laesst_sich_nicht_allein_uebernehmen()
    {
        var a = _app.Admin();
        _app.As("zweite", "Administrator");   // zweite aktive administrierende Person
        _app.As("dritte", "Administrator");
        var id = _app.ScalarLong("SELECT id FROM users WHERE login='dritte'");
        _app.Sql($"UPDATE users SET active=0 WHERE id={id}");

        // Passwort setzen wartet, auch wenn das Konto gesperrt ist.
        var pw = await (await a.PostAsJsonAsync($"/api/users/{id}/password", new { @new = "ganz-neues-passwort-1" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(pw.GetProperty("pending").GetBoolean());
        (await a.PostAsync($"/api/users/{id}/reject", null)).EnsureSuccessStatusCode();

        // Wieder aktivieren wartet auf eine zweite Person.
        var r = await (await a.PutAsJsonAsync($"/api/users/{id}", new { active = true })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(PendingChangesText, r.GetProperty("pendingChange").GetString());
        Assert.Equal(0, _app.ScalarLong($"SELECT active FROM users WHERE id={id}"));
        Assert.Equal(HttpStatusCode.Forbidden, (await a.PostAsync($"/api/users/{id}/confirm", null)).StatusCode);
        (await _app.As("zweite", "Administrator").PostAsync($"/api/users/{id}/confirm", null)).EnsureSuccessStatusCode();
        Assert.Equal(1, _app.ScalarLong($"SELECT active FROM users WHERE id={id}"));
    }

    private const string PendingChangesText = "Wieder aktivieren";

    [Fact]
    public async Task Passwort_eines_Freigebers_setzt_niemand_allein()
    {
        var a = _app.Admin();
        _app.As("zweite", "Administrator");
        _app.As("frei", "Freigeber");
        _app.As("nurautor", "Autor");
        var frei = _app.ScalarLong("SELECT id FROM users WHERE login='frei'");
        var autor = _app.ScalarLong("SELECT id FROM users WHERE login='nurautor'");
        var r = await (await a.PostAsJsonAsync($"/api/users/{frei}/password", new { @new = "ganz-neues-passwort-1" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(r.GetProperty("pending").GetBoolean());
        r = await (await a.PostAsJsonAsync($"/api/users/{autor}/password", new { @new = "ganz-neues-passwort-1" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(r.GetProperty("pending").GetBoolean());
    }

    [Fact]
    public async Task Archiviertes_Release_bleibt_auf_allen_Wegen_unveraendert()
    {
        var admin = _app.Admin();
        var (rid, approver) = await Flow.SealedRelease(_app, "Abgeschlossen");
        var eid = _app.ScalarLong($"SELECT id FROM entries WHERE release_id={rid} LIMIT 1");
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        (await approver.PostAsync($"/api/releases/{rid}/archive", null)).EnsureSuccessStatusCode();

        async Task Blocked(Task<HttpResponseMessage> call)
        {
            var r = await call;
            Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
            Assert.Contains("archiviert", await r.Content.ReadAsStringAsync());
        }
        await Blocked(admin.PostAsJsonAsync($"/api/releases/{rid}/entries", new { category = "Neu", title = "Nachtrag" }));
        await Blocked(admin.PutAsJsonAsync($"/api/entries/{eid}", new { title = "Anders" }));
        await Blocked(admin.DeleteAsync($"/api/entries/{eid}"));
        await Blocked(admin.PostAsJsonAsync($"/api/entries/{eid}/comments", new { text = "Hallo" }));
        await Blocked(admin.PutAsJsonAsync($"/api/releases/{rid}/apps", new { appIds = Array.Empty<long>() }));
        await Blocked(admin.PutAsJsonAsync($"/api/releases/{rid}/planned", new { planned = "2027-05-05" }));
        await Blocked(admin.PutAsJsonAsync($"/api/releases/{rid}/live/steps", new { steps = Array.Empty<object>() }));
        await Blocked(admin.PostAsJsonAsync($"/api/releases/{rid}/recipients", new { name = "X", email = "x@example.org", audience = "business" }));
        await Blocked(admin.PutAsJsonAsync($"/api/RELEASES/{rid}/apps/", new { appIds = Array.Empty<long>() }));
        Assert.Equal("Freigegeben", (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}")).GetProperty("release").GetProperty("status").GetString());

        // Lesen bleibt, und ein anderes Release ist nicht betroffen.
        (await admin.GetAsync($"/api/releases/{rid}/entries")).EnsureSuccessStatusCode();
        var other = await Flow.Release(admin, "Offen");
        (await admin.PostAsJsonAsync($"/api/releases/{other}/entries", new { category = "Neu", title = "Geht" })).EnsureSuccessStatusCode();
    }

    [Fact]
    public void Archiv_Sperre_laesst_Versand_und_Soll_Ist_zu()
    {
        var db = _app.Services.GetRequiredService<Db>();
        Assert.False(ArchiveGuard.Blocks(db, "GET", "/api/releases/1/entries"));
        Assert.False(ArchiveGuard.Blocks(db, "POST", "/api/releases"));
        Assert.False(ArchiveGuard.Blocks(db, "POST", "/api/releases/999999/entries"));
    }

    [Fact]
    public async Task Applikationen_aendern_nach_dem_Go_oeffnet_das_Release()
    {
        var admin = _app.Admin();
        var (rid, _) = await Flow.SealedRelease(_app, "Mit Apps");
        var app = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "CRM", customer = "Musterbank AG", status = "Aktiv" }));
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/apps", new { appIds = new[] { app } })).EnsureSuccessStatusCode();
        Assert.Equal("Entwurf", (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}")).GetProperty("release").GetProperty("status").GetString());
    }
}
