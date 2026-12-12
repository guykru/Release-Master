using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Auth;

namespace ReleaseMaster.Tests;

/// <summary>Prüfung 12.12.2026 (Security Guidance): Passwort vergessen nach Rollenwechsel und im Demo-Modus.</summary>
public sealed class SecurityGuidanceReviewTests
{
    private static async Task<long> RequestId(HttpClient admin) =>
        (await admin.GetFromJsonAsync<JsonElement>("/api/password-resets")).EnumerateArray().Single().GetProperty("id").GetInt64();

    private static async Task<string> Code(HttpClient admin, long id)
    {
        var r = await admin.PostAsync($"/api/password-resets/{id}/code", null);
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;
    }

    [Fact]
    public async Task Code_gilt_nicht_mehr_wenn_das_Konto_inzwischen_Administrator_ist()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        app.As("c-admin", "Administrator");
        app.As("anna", "Autor");
        (await app.CreateClient().PostAsJsonAsync("/api/auth/forgot", new { login = "anna" })).EnsureSuccessStatusCode();
        var code = await Code(admin, await RequestId(admin));
        // Rolle auf einem Weg ohne Schliessen des Antrags erhöht: Beim Einlösen wird neu geprüft.
        app.Sql("UPDATE users SET roles='Administrator' WHERE login='anna'");
        var r = await app.CreateClient().PostAsJsonAsync("/api/auth/reset", new { login = "anna", code, @new = "ganz-neues-passwort-42" });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Passwort vergessen: Code ungültig", app.Strings("SELECT action FROM audit"));
        Assert.Equal(PasswordResets.Expired, app.Strings("SELECT state FROM password_resets").Single());
    }

    [Fact]
    public async Task Bestaetigte_Adminrolle_schliesst_offenen_Antrag()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        var c = app.As("c-admin", "Administrator");
        app.As("anna", "Autor");
        (await app.CreateClient().PostAsJsonAsync("/api/auth/forgot", new { login = "anna" })).EnsureSuccessStatusCode();
        var code = await Code(admin, await RequestId(admin));
        var id = app.ScalarLong("SELECT id FROM users WHERE login='anna'");
        app.Sql("UPDATE users SET pending_roles='Administrator', pending_by='admin' WHERE login='anna'");
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync($"/api/users/{id}/confirm", null)).StatusCode);
        Assert.Equal(PasswordResets.Expired, app.Strings("SELECT state FROM password_resets").Single());
        var r = await app.CreateClient().PostAsJsonAsync("/api/auth/reset", new { login = "anna", code, @new = "ganz-neues-passwort-42" });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task Im_Demo_Modus_kein_Passwort_vergessen()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        (await admin.PostAsJsonAsync("/api/demo/start", new { confirm = "DEMO" })).EnsureSuccessStatusCode();
        var r = await admin.PostAsJsonAsync("/api/auth/forgot", new { login = "admin" });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/auth/reset", new { login = "admin", code = "AAAA-AAAA", @new = "ganz-neues-passwort-42" })).StatusCode);
    }
}
