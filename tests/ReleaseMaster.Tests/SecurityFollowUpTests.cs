using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Folgepaket zur Prüfung 12.12.2026: Vier-Augen für Anmelde-Einstellungen, Freigaben nur aus config.json, Abmelden.</summary>
public sealed class SecurityFollowUpTests
{
    private static string Setting(AppFactory app, string key) =>
        app.Strings($"SELECT value FROM settings WHERE key='{key}'").FirstOrDefault() ?? "";

    [Fact]
    public async Task Anmelde_Einstellung_braucht_eine_zweite_Person()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        var c = app.As("c-admin", "Administrator");
        var r = await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Auth:AdminGroup"] = "FIRMA\\Alle", ["General:Company"] = "Firma AG" });
        r.EnsureSuccessStatusCode();
        Assert.True((await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pending").GetBoolean());
        // Andere Einstellungen gelten sofort, die Anmelde-Einstellung noch nicht.
        Assert.Equal("Firma AG", Setting(app, "General:Company"));
        Assert.Equal("", Setting(app, "Auth:AdminGroup"));
        var seen = new { values = new Dictionary<string, string> { ["Auth:AdminGroup"] = "FIRMA\\Alle" } };
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync("/api/settings/auth-pending/confirm", seen)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/settings/auth-pending/confirm", seen)).StatusCode);
        Assert.Equal("FIRMA\\Alle", Setting(app, "Auth:AdminGroup"));
        Assert.Equal(JsonValueKind.Null, (await admin.GetFromJsonAsync<JsonElement>("/api/settings/auth-pending")).GetProperty("values").ValueKind);
        Assert.Contains(app.Strings("SELECT detail FROM audit WHERE action='Anmelde-Einstellung geändert'"), d => d.Contains("bestätigt von c-admin"));

        // Verwerfen darf auch die beantragende Person.
        (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Auth:AdminGroup"] = "FIRMA\\Andere" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync("/api/settings/auth-pending")).StatusCode);
        Assert.Equal("FIRMA\\Alle", Setting(app, "Auth:AdminGroup"));
    }

    [Fact]
    public async Task Allein_als_Administrator_gilt_die_Anmelde_Einstellung_sofort()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        var r = await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Auth:AdminGroup"] = "FIRMA\\RM" });
        Assert.False((await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pending").GetBoolean());
        Assert.Equal("FIRMA\\RM", Setting(app, "Auth:AdminGroup"));
    }

    [Fact]
    public async Task Freigaben_nur_wenn_in_config_json_erlaubt()
    {
        using (var app = new AppFactory())
        {
            var admin = app.Admin();
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Mail:PickupDirectory"] = @"\\angreifer\x" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/backup/test-folder", new { folder = "//angreifer/x" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/backup/settings", new { folder = "//angreifer/x/sub", enabled = false })).StatusCode);
        }
        using (var app = new AppFactory(new Dictionary<string, string?> { [SharePaths.Key] = @"\\nas\sicherung" }))
        {
            var admin = app.Admin();
            Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/backup/settings", new { folder = "//NAS/Sicherung/rm", enabled = false })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/backup/settings", new { folder = "//nas/andere", enabled = false })).StatusCode);
        }
    }

    [Theory]
    [InlineData(@"\\server\share\x", @"\\server\share")]
    [InlineData("//server/share", @"\\server\share")]
    [InlineData(@"\\?\UNC\server\share", "")]
    [InlineData(@"\\.\pipe\x", "")]
    [InlineData(@"D:\Sicherung", "")]
    [InlineData(@"\??\UNC\angreifer\x", "")]
    [InlineData(@"/\angreifer\x", @"\\angreifer\x")]
    public void Freigabe_wird_erkannt(string path, string root) => Assert.Equal(root, SharePaths.Root(path));

    [Fact]
    public async Task Abmelden_bei_eigenen_Benutzern_ohne_Weiterleitung()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        var r = await (await admin.PostAsync("/api/auth/logout", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(r.GetProperty("windows").GetBoolean());
        Assert.False(r.TryGetProperty("logoutUrl", out _));
    }

    [Theory]
    [InlineData(@"\??\UNC\angreifer\x")]
    [InlineData(@"/??/UNC/angreifer/x")]
    [InlineData(@"/\angreifer\x")]
    public void NT_Pfade_und_gemischte_Trenner_gelten_als_Freigabe(string path)
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [SharePaths.Key] = @"\\nas\sicherung" }).Build();
        Assert.True(SharePaths.IsShare(path));
        Assert.NotNull(SharePaths.Problem(path, cfg));
    }

    [Fact]
    public async Task Bestaetigt_wird_nur_der_angezeigte_Antrag()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        var c = app.As("c-admin", "Administrator");
        (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Auth:AdminGroup"] = "FIRMA\\RM-Admins" })).EnsureSuccessStatusCode();
        var seen = new { values = new Dictionary<string, string> { ["Auth:AdminGroup"] = "FIRMA\\RM-Admins" } };
        // Die beantragende Person tauscht den Antrag aus, nachdem die zweite Person ihn angesehen hat.
        (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Auth:AdminGroup"] = "FIRMA\\Domain Users" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync("/api/settings/auth-pending/confirm", seen)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync("/api/settings/auth-pending/confirm", new { })).StatusCode);
        Assert.Equal("", Setting(app, "Auth:AdminGroup"));
    }
}
