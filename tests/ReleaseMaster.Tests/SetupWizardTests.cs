using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ReleaseMaster.Tests;

/// <summary>Geführte Ersteinrichtung im Servermodus (Container): Code, Adresse, Anmeldeart, Datenbank, Administrator.</summary>
public class SetupWizardTests
{
    private static AppFactory Server(params (string Key, string? Value)[] extra)
    {
        var s = new Dictionary<string, string?> { ["Server:Mode"] = "Server", ["Setup:AutoRestart"] = "false" };
        foreach (var (k, v) in extra) s[k] = v;
        return new AppFactory(s);
    }

    private static string Code(AppFactory app) => File.ReadAllText(Path.Combine(app.DataDir, "ersteinrichtung.txt")).Trim();

    [Fact]
    public async Task Im_Servermodus_fuehrt_der_Assistent_und_verraet_ohne_Code_nichts()
    {
        using var app = Server();
        var http = app.CreateClient();
        var s = await http.GetFromJsonAsync<JsonElement>("/api/auth/status");
        Assert.True(s.GetProperty("guided").GetBoolean());
        Assert.False(s.GetProperty("restartPending").GetBoolean());
        var r = await http.PostAsJsonAsync("/api/setup/check", new { code = "falsch" });
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.DoesNotContain("Sqlite", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Am_Einzelplatz_bleibt_es_beim_einfachen_Formular()
    {
        using var app = new AppFactory();
        var s = await app.CreateClient().GetFromJsonAsync<JsonElement>("/api/auth/status");
        Assert.True(s.GetProperty("needsSetup").GetBoolean());
        Assert.False(s.GetProperty("guided").GetBoolean());
    }

    [Fact]
    public async Task Falsche_Codes_werden_nach_5_Versuchen_gebremst()
    {
        using var app = Server();
        var http = app.CreateClient();
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Forbidden, (await http.PostAsJsonAsync("/api/setup/check", new { code = "falsch" })).StatusCode);
        // Auch der richtige Code wartet jetzt, sonst liesse sich weiter raten.
        Assert.Equal((HttpStatusCode)429, (await http.PostAsJsonAsync("/api/setup/check", new { code = Code(app) })).StatusCode);
        Assert.Equal((HttpStatusCode)429, (await http.PostAsJsonAsync("/api/setup", new { code = Code(app), login = "a", password = AppFactory.Password })).StatusCode);
    }

    [Fact]
    public async Task Mit_Code_zeigt_der_Assistent_was_feststeht()
    {
        using var app = Server(("General:BaseUrl", "https://rm.firma.ch"), ("Auth:InitialAdmin", "chefin"));
        // Aus dem Chat kopiert, mit unsichtbaren Zeichen und Bindestrich: zählt trotzdem.
        var pasted = "\u200B " + Code(app)[..6].ToLowerInvariant() + "-\u2060" + Code(app)[6..] + "\uFEFF\n";
        var c = await (await app.CreateClient().PostAsJsonAsync("/api/setup/check", new { code = pasted })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(c.GetProperty("baseUrl").GetProperty("locked").GetBoolean());
        Assert.Equal("https://rm.firma.ch", c.GetProperty("baseUrl").GetProperty("value").GetString());
        var auth = c.GetProperty("auth");
        Assert.False(auth.GetProperty("locked").GetBoolean());
        Assert.Equal("chefin", auth.GetProperty("initialAdmin").GetString());
        // Ohne Client-Secret (Datei) ist das Firmenkonto nicht wählbar; das Secret kommt nie über den Browser.
        Assert.Contains("Client-Secret", auth.GetProperty("problems").GetProperty("Oidc").GetString());
        Assert.False(string.IsNullOrEmpty(c.GetProperty("db").GetProperty("text").GetString()));
    }

    [Fact]
    public async Task Eigene_Benutzer_mit_Adresse_aus_dem_Assistenten()
    {
        using var app = Server();
        var http = app.CreateClient();
        var r = await http.PostAsJsonAsync("/api/setup", new { code = Code(app), login = "admin", display = "Admin", password = AppFactory.Password, baseUrl = "https://rm.firma.ch/", mode = "Local" });
        r.EnsureSuccessStatusCode();
        Assert.Equal("https://rm.firma.ch", Assert.Single(app.Strings("SELECT value FROM settings WHERE key='General:BaseUrl'")));
        Assert.False(File.Exists(Path.Combine(app.DataDir, "ersteinrichtung.txt")));
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Eine_feste_Adresse_ueberschreibt_der_Assistent_nicht()
    {
        using var app = Server(("General:BaseUrl", "https://fest.firma.ch"));
        var r = await app.CreateClient().PostAsJsonAsync("/api/setup", new { code = Code(app), login = "admin", password = AppFactory.Password, baseUrl = "https://boese.example" });
        r.EnsureSuccessStatusCode();
        Assert.Empty(app.Strings("SELECT value FROM settings WHERE key='General:BaseUrl'"));
    }

    [Fact]
    public async Task Ungueltige_Adresse_wird_abgelehnt()
    {
        using var app = Server();
        var r = await app.CreateClient().PostAsJsonAsync("/api/setup", new { code = Code(app), login = "admin", password = AppFactory.Password, baseUrl = "javascript:alert(1)" });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal(0, app.ScalarLong("SELECT COUNT(*) FROM users"));
    }

    [Fact]
    public async Task Firmenkonto_ohne_Secret_geht_nicht()
    {
        using var app = Server(("Auth:InitialAdmin", "chefin@firma.ch"));
        var r = await app.CreateClient().PostAsJsonAsync("/api/setup", new { code = Code(app), mode = "Oidc", oidcAuthority = "https://login.example/v2.0", oidcClientId = "abc" });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Empty(app.Strings("SELECT value FROM settings WHERE key='Auth:Mode'"));
    }

    [Fact]
    public async Task Firmenkonto_wird_gespeichert_gilt_nach_dem_Neustart_und_sperrt_die_Einrichtung()
    {
        using var app = Server(("Auth:InitialAdmin", "chefin@firma.ch"), ("Auth:Oidc:ClientSecret", "geheim"));
        var http = app.CreateClient();
        var r = await http.PostAsJsonAsync("/api/setup", new { code = Code(app), mode = "Oidc", oidcAuthority = "https://login.example/v2.0", oidcClientId = "abc", baseUrl = "https://rm.firma.ch" });
        r.EnsureSuccessStatusCode();
        Assert.Equal("manual", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("restart").GetString());
        Assert.Equal("Oidc", Assert.Single(app.Strings("SELECT value FROM settings WHERE key='Auth:Mode'")));
        Assert.Equal("https://login.example/v2.0", Assert.Single(app.Strings("SELECT value FROM settings WHERE key='Auth:Oidc:Authority'")));
        Assert.Equal(0, app.ScalarLong("SELECT COUNT(*) FROM users"));
        Assert.False(File.Exists(Path.Combine(app.DataDir, "ersteinrichtung.txt")));
        var s = await http.GetFromJsonAsync<JsonElement>("/api/auth/status");
        Assert.False(s.GetProperty("needsSetup").GetBoolean());
        Assert.True(s.GetProperty("restartPending").GetBoolean());
        // Bis zum Neustart lässt sich weder ein Administrator anlegen noch die Anmeldeart nochmals wechseln.
        Assert.Equal(HttpStatusCode.Conflict, (await http.PostAsJsonAsync("/api/setup", new { code = "egal", login = "boese", password = AppFactory.Password })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await http.PostAsJsonAsync("/api/setup/check", new { code = "egal" })).StatusCode);
        Assert.Contains("Ersteinrichtung", app.Strings("SELECT action FROM audit"));
    }

    [Fact]
    public async Task Firmenkonto_nur_mit_https_Adresse()
    {
        using var app = Server(("Auth:InitialAdmin", "chefin@firma.ch"), ("Auth:Oidc:ClientSecret", "geheim"));
        var r = await app.CreateClient().PostAsJsonAsync("/api/setup", new { code = Code(app), mode = "Oidc", oidcAuthority = "http://login.example", oidcClientId = "abc" });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task Festgelegte_Anmeldeart_laesst_sich_nicht_wechseln()
    {
        using var app = Server(("Auth:Mode", "Local"), ("Auth:InitialAdmin", "chefin@firma.ch"), ("Auth:Oidc:ClientSecret", "geheim"));
        var r = await app.CreateClient().PostAsJsonAsync("/api/setup", new { code = Code(app), mode = "Oidc", oidcAuthority = "https://login.example/v2.0", oidcClientId = "abc" });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
    }

    [Fact]
    public async Task Am_Einzelplatz_waehlt_der_Browser_keine_Anmeldeart()
    {
        using var app = new AppFactory(new Dictionary<string, string?> { ["Auth:InitialAdmin"] = "chefin", ["Auth:Oidc:ClientSecret"] = "geheim" });
        var code = File.ReadAllText(Path.Combine(app.DataDir, "ersteinrichtung.txt")).Trim();
        var r = await app.CreateClient().PostAsJsonAsync("/api/setup", new { code, mode = "Oidc", oidcAuthority = "https://login.example/v2.0", oidcClientId = "abc" });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task Windows_im_Container_braucht_Keytab_und_benannten_Administrator()
    {
        if (OperatingSystem.IsWindows() || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KRB5_KTNAME"))) return;
        using var app = Server(("Auth:InitialAdmin", @"FIRMA\chefin"));
        var r = await app.CreateClient().PostAsJsonAsync("/api/setup", new { code = Code(app), mode = "Windows" });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Keytab", await r.Content.ReadAsStringAsync());
    }
}
