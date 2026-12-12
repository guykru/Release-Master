using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Api;

namespace ReleaseMaster.Tests;

/// <summary>Logikprüfung 12.12.2026: Archiv-Sperre bei anderen Schreibweisen der Kennung, Inventar ins archivierte Release,
/// Passwort vergessen mit zwei Administratoren, eigener Zähler für Einlösungen, Audit-Suche mit langem Begriff.</summary>
public sealed class LogicReviewTests
{
    private static async Task<(AppFactory App, long Rid, long Eid)> Archived()
    {
        var app = new AppFactory();
        var (rid, approver) = await Flow.SealedRelease(app, "Abgeschlossen");
        var eid = app.ScalarLong($"SELECT id FROM entries WHERE release_id={rid} LIMIT 1");
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        (await approver.PostAsync($"/api/releases/{rid}/archive", null)).EnsureSuccessStatusCode();
        return (app, rid, eid);
    }

    [Theory]
    [InlineData("+{0}")]
    [InlineData("%20{0}")]
    [InlineData("%2B{0}")]
    [InlineData("0{0}")]
    public async Task Archiv_Sperre_gilt_fuer_jede_Schreibweise_der_Kennung(string pattern)
    {
        var (app, rid, eid) = await Archived();
        using var _ = app;
        var admin = app.Admin();
        var r = await admin.PostAsJsonAsync($"/api/releases/{string.Format(pattern, rid)}/entries", new { category = "Neu", title = "Nachtrag" });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/entries/{string.Format(pattern, eid)}")).StatusCode);
        Assert.Equal(1, app.ScalarLong($"SELECT COUNT(*) FROM entries WHERE release_id={rid}"));
        Assert.Equal("Freigegeben", app.Strings($"SELECT status FROM releases WHERE id={rid}").Single());
    }

    [Fact]
    public async Task Inventar_schreibt_nicht_ins_archivierte_Release()
    {
        var (app, rid, _) = await Archived();
        using var __ = app;
        var r = await app.Admin().PostAsJsonAsync("/api/apps/inventory/commit", new
        {
            file = "inv.json", computer = "SRV-TEST-0001", customer = "Musterbank AG", releaseId = rid,
            kbs = new[] { new { id = "KB5000001", kind = "Update", installedOn = "26-11-2026" } },
        });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(1, app.ScalarLong($"SELECT COUNT(*) FROM entries WHERE release_id={rid}"));
        Assert.Equal("Freigegeben", app.Strings($"SELECT status FROM releases WHERE id={rid}").Single());
    }

    [Fact]
    public async Task Zwei_Administratoren_kein_Code_fuer_den_anderen_Admin()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        app.As("b-admin", "Administrator");
        (await app.CreateClient().PostAsJsonAsync("/api/auth/forgot", new { login = "b-admin" })).EnsureSuccessStatusCode();
        var id = (await admin.GetFromJsonAsync<JsonElement>("/api/password-resets")).EnumerateArray().Single().GetProperty("id").GetInt64();
        // Entscheid Guy 12.12.2026: Sonst löste der erstellende Admin den Code selbst ein und bestätigte sich als b-admin.
        var r = await admin.PostAsync($"/api/password-resets/{id}/code", null);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Contains("notfall-admin", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Zwei_Administratoren_Passwort_des_anderen_nur_per_Notfallbefehl()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        app.As("b-admin", "Administrator");
        var bid = app.ScalarLong("SELECT id FROM users WHERE login='b-admin'");
        // Entscheid Guy 12.12.2026: Weder sofort noch mit Zustimmung von b-admin (der Admin kennte das Passwort).
        var r = await admin.PostAsJsonAsync($"/api/users/{bid}/password", new { @new = "ganz-neues-passwort-42" });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Contains("notfall-admin", await r.Content.ReadAsStringAsync());
        Assert.Equal("", app.Strings($"SELECT pending_change FROM users WHERE id={bid}").Single());
        Assert.NotEqual(HttpStatusCode.OK, (await app.CreateClient().PostAsJsonAsync("/api/auth/login", new { login = "b-admin", password = "ganz-neues-passwort-42" })).StatusCode);
    }

    [Fact]
    public async Task Mit_drei_Administratoren_wartet_Passwort_setzen_weiter()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        app.As("b-admin", "Administrator");
        app.As("c-admin", "Administrator");
        var bid = app.ScalarLong("SELECT id FROM users WHERE login='b-admin'");
        (await admin.PostAsJsonAsync($"/api/users/{bid}/password", new { @new = "ganz-neues-passwort-42" })).EnsureSuccessStatusCode();
        Assert.NotEqual("", app.Strings($"SELECT pending_change FROM users WHERE id={bid}").Single());
        // Die betroffene Person bestätigt ihr neues Passwort nicht selbst: Die beantragende Person kennt es.
        Assert.Equal(HttpStatusCode.Forbidden, (await Flow.ConfirmUser(app.As("b-admin", "Administrator"), bid)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Flow.ConfirmUser(app.As("c-admin", "Administrator"), bid)).StatusCode);
    }

    [Fact]
    public async Task Einloesungen_sperren_die_Anmeldung_derselben_Adresse_nicht()
    {
        using var app = new AppFactory();
        app.Admin();
        var c = app.CreateClient();
        for (var i = 0; i < 31; i++)
            await c.PostAsJsonAsync("/api/auth/reset", new { login = "niemand" + i, code = "ABCD-EFGH", @new = "ganz-neues-passwort-42" });
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/auth/login", new { login = "admin", password = AppFactory.Password })).StatusCode);
    }

    [Fact]
    public async Task Langer_Suchbegriff_im_Audit_filtert_weiter()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        var list = await admin.GetFromJsonAsync<JsonElement>("/api/audit?q=" + new string('x', 250));
        Assert.Equal(0, list.GetArrayLength());
    }
}
