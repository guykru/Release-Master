using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ReleaseMaster.Tests;

/// <summary>Einfacher Modus: Release erfassen und ohne Prüfung als PDF veröffentlichen. Eigene App, weil der Schalter global gilt.</summary>
public sealed class SimpleModeTests(AppFactory app) : IClassFixture<AppFactory>
{
    private async Task<string> Mode(HttpClient who) =>
        (await who.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("workflow").GetString()!;

    private static object Simple(string title, string description = "Kurz beschrieben") => new { category = "Neu", title, description };

    [Fact]
    public async Task Einfacher_Modus_veroeffentlicht_ohne_Pruefung_und_laesst_sich_zurueckschalten()
    {
        var admin = app.Admin();
        var autor = app.As("einfach-autor", "Autor");
        var leser = app.As("einfach-leser", "Leser");

        // Vorgabe: voller Ablauf. Veröffentlichen ohne Prüfung ist gesperrt.
        Assert.Equal("Voll", await Mode(autor));
        var rid = await Flow.Id(await autor.PostAsJsonAsync("/api/releases", new { name = "E-Banking 4.2", planned = "2026-12-14" }));
        await Flow.Id(await autor.PostAsJsonAsync($"/api/releases/{rid}/entries", Simple("QR-Rechnung scannen")));
        Assert.Equal(HttpStatusCode.Conflict, (await autor.PostAsync($"/api/releases/{rid}/publish", null)).StatusCode);

        // Nur Administratoren schalten um, auch nicht über den allgemeinen Einstellungs-Endpunkt.
        Assert.Equal(HttpStatusCode.Forbidden, (await autor.PutAsJsonAsync("/api/settings/workflow", new { value = "Einfach" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Workflow:Mode"] = "Einfach" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/settings/workflow", new { value = "Halb" })).StatusCode);

        // Allein-Administrator: gilt sofort und steht im Audit-Trail.
        var on = await admin.PutAsJsonAsync("/api/settings/workflow", new { value = "Einfach" });
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        Assert.False((await on.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pending").GetBoolean());
        Assert.Equal("Einfach", await Mode(autor));
        Assert.Contains("Voll → Einfach", await admin.GetStringAsync("/api/audit"));

        // Leser dürfen nicht veröffentlichen; ein Eintrag ohne Beschreibung hält auf.
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.PostAsync($"/api/releases/{rid}/publish", null)).StatusCode);
        var leer = await Flow.Id(await autor.PostAsJsonAsync($"/api/releases/{rid}/entries", Simple("Ohne Text", "")));
        var blocked = await autor.PostAsync($"/api/releases/{rid}/publish", null);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("Ohne Text", await blocked.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await autor.DeleteAsync($"/api/entries/{leer}")).StatusCode);

        // Der Autor veröffentlicht selbst: ohne Ticket, Test, Rollback, Freigabe.
        var pub = await autor.PostAsync($"/api/releases/{rid}/publish", null);
        Assert.Equal(HttpStatusCode.OK, pub.StatusCode);
        var body = await pub.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("v1.0", body.GetProperty("version").GetString());
        var sid = body.GetProperty("id").GetInt64();
        var html = await autor.GetStringAsync($"/api/archive/{sid}/html");
        Assert.Contains("Veröffentlicht von einfach-autor", html);
        Assert.Contains("im einfachen Modus", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Freigegeben von", html);
        Assert.True((await autor.GetFromJsonAsync<JsonElement>($"/api/archive/{sid}/verify")).GetProperty("ok").GetBoolean());
        var pdf = await autor.GetAsync($"/api/archive/{sid}/pdf");
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType!.MediaType);
        var audit = await admin.GetStringAsync("/api/audit");
        Assert.Contains("Release veröffentlicht (einfacher Modus)", audit);
        var cockpit = await autor.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/cockpit");
        Assert.Equal("Veröffentlicht", cockpit.GetProperty("stage").GetString());

        // Neuer Eintrag: zurück auf Entwurf, nächste Veröffentlichung ist v2.0.
        await Flow.Id(await autor.PostAsJsonAsync($"/api/releases/{rid}/entries", Simple("Daueraufträge pausieren")));
        Assert.Equal("Entwurf", (await autor.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/cockpit")).GetProperty("stage").GetString());
        var again = await autor.PostAsync($"/api/releases/{rid}/publish", null);
        Assert.Equal("v2.0", (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetString());

        // Zurück zum vollen Ablauf: gilt sofort, Veröffentlichen ohne Prüfung wieder gesperrt, Daten bleiben.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/settings/workflow", new { value = "Voll" })).StatusCode);
        Assert.Equal("Voll", await Mode(autor));
        var rid2 = await Flow.Id(await autor.PostAsJsonAsync("/api/releases", new { name = "Nach dem Zurückschalten" }));
        await Flow.Id(await autor.PostAsJsonAsync($"/api/releases/{rid2}/entries", Simple("Etwas")));
        Assert.Equal(HttpStatusCode.Conflict, (await autor.PostAsync($"/api/releases/{rid2}/publish", null)).StatusCode);
        Assert.Equal(2, (await autor.GetFromJsonAsync<JsonElement>("/api/archive")).GetArrayLength());
        var full = await autor.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/cockpit");
        // Ohne Prüfung Veröffentlichtes gilt im vollen Ablauf nicht als freigegeben: zurück in Arbeit, kein Go-Live, kein Versand.
        Assert.NotEqual("Go-Live", full.GetProperty("stage").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/releases/{rid}/live/start", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/releases/{rid}/send", null)).StatusCode);
        Assert.Contains("Releases zurück in Arbeit", await admin.GetStringAsync("/api/audit"));
    }
}

/// <summary>Mit zweitem Administrator braucht das Lockern auf den einfachen Modus eine Bestätigung, wie bei der Freigaberegel.</summary>
public sealed class SimpleModeTwoAdminTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Einschalten_braucht_zweiten_Administrator_Ausschalten_gilt_sofort()
    {
        var admin = app.Admin();
        var zweiter = app.As("admin2", "Administrator");
        var r = await admin.PutAsJsonAsync("/api/settings/workflow", new { value = "Einfach" });
        Assert.True((await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pending").GetBoolean());
        var state = await admin.GetFromJsonAsync<JsonElement>("/api/settings/workflow");
        Assert.Equal("Voll", state.GetProperty("value").GetString());
        Assert.Equal("Einfach", state.GetProperty("pending").GetString());

        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsync("/api/settings/workflow/confirm", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await zweiter.PostAsJsonAsync("/api/settings/workflow/confirm", new { value = "Einfach" })).StatusCode);
        Assert.Equal("Einfach", (await admin.GetFromJsonAsync<JsonElement>("/api/settings/workflow")).GetProperty("value").GetString());
        Assert.Contains("bestätigt von admin2", await admin.GetStringAsync("/api/audit"));

        var back = await admin.PutAsJsonAsync("/api/settings/workflow", new { value = "Voll" });
        Assert.False((await back.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pending").GetBoolean());
        Assert.Equal("Voll", (await admin.GetFromJsonAsync<JsonElement>("/api/settings/workflow")).GetProperty("value").GetString());
    }
}
