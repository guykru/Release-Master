using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ReleaseMaster.Tests;

public sealed class ApiTests(AppFactory app) : IClassFixture<AppFactory>
{
    private readonly HttpClient _http = app.Admin();

    private async Task<long> NewRelease(string name = "Kernbank 2026.12")
    {
        var r = await _http.PostAsJsonAsync("/api/releases", new { name, customer = "Musterbank AG", planned = "2026-12-15" });
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
    }

    [Fact]
    public async Task Eintrag_fuer_unbekanntes_Release_gibt_404()
    {
        var r = await _http.PostAsJsonAsync("/api/releases/999999/entries", new { category = "Neu" });
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
    }

    [Fact]
    public async Task Eintraege_eines_unbekannten_Release_geben_404()
    {
        var r = await _http.GetAsync("/api/releases/999999/entries");
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
    }

    [Fact]
    public async Task Fremder_Hostname_wird_abgewiesen()
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/releases");
        req.Headers.Host = "boese.example:5080";
        var r = await _http.SendAsync(req);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Theory]
    [InlineData("kein-datum")]
    [InlineData("15.12.2026")]
    [InlineData("2026-13-40")]
    public async Task Ungueltiges_Einfuehrungsdatum_wird_abgewiesen(string planned)
    {
        var r = await _http.PostAsJsonAsync("/api/releases", new { name = "X", planned });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task Leeres_Einfuehrungsdatum_ist_erlaubt()
    {
        var r = await _http.PostAsJsonAsync("/api/releases", new { name = "Ohne Datum", planned = "" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
    }

    [Fact]
    public async Task Unbekannte_Kategorie_wird_abgewiesen()
    {
        var id = await NewRelease();
        var r = await _http.PostAsJsonAsync($"/api/releases/{id}/entries", new { category = "Quatsch" });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task Unbekannte_Kategorie_wird_auch_beim_Aendern_abgewiesen()
    {
        var id = await NewRelease();
        var e = await _http.PostAsJsonAsync($"/api/releases/{id}/entries", new { category = "Neu" });
        var eid = (await e.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        var r = await _http.PutAsJsonAsync($"/api/entries/{eid}", new { category = "Quatsch", rev = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task Ueberlanger_Titel_wird_abgewiesen()
    {
        var id = await NewRelease();
        var r = await _http.PostAsJsonAsync($"/api/releases/{id}/entries", new { category = "Neu", title = new string('x', 301) });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task Ueberlanger_Releasename_wird_abgewiesen()
    {
        var r = await _http.PostAsJsonAsync("/api/releases", new { name = new string('x', 201) });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task Eintrag_laesst_sich_anlegen_aendern_und_entfernen()
    {
        var id = await NewRelease();
        var e = await _http.PostAsJsonAsync($"/api/releases/{id}/entries", new { category = "Sicherheit", title = "TLS 1.3" });
        var eid = (await e.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();

        var put = await _http.PutAsJsonAsync($"/api/entries/{eid}", new { category = "Neu", title = "TLS 1.3 überall", rev = 1 });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var list = await _http.GetFromJsonAsync<JsonElement>($"/api/releases/{id}/entries");
        Assert.Equal("TLS 1.3 überall", list[0].GetProperty("title").GetString());

        Assert.Equal(HttpStatusCode.OK, (await _http.DeleteAsync($"/api/entries/{eid}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync($"/api/entries/{eid}")).StatusCode);
    }

    [Fact]
    public async Task Startseite_wird_mit_Schutz_Headern_ausgeliefert()
    {
        var r = await _http.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var csp = string.Join(";", r.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("default-src 'self'", csp);
        Assert.DoesNotContain("unsafe-inline", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.Equal("nosniff", r.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.False(r.Headers.Contains("Server"));
    }

    [Fact]
    public async Task Startseite_enthaelt_kein_eingebettetes_Skript()
    {
        // Die strenge Content-Security-Policy würde eingebettete Skripte und Stile blockieren.
        var html = await _http.GetStringAsync("/");
        Assert.DoesNotContain("<style", html);
        Assert.DoesNotMatch(@"<script(?![^>]*\bsrc=)", html);
        var scripts = await Frontend.Scripts(_http);
        Assert.True(scripts.Count >= 10, "index.html lädt die Skripte unter js/");
        Assert.Equal("/js/99-start.js", scripts[^1]);
        foreach (var s in scripts) Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync(s)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/app.css")).StatusCode);
    }

    [Theory]
    [InlineData("/fonts/plex-sans-400.woff2")]
    [InlineData("/fonts/plex-sans-500.woff2")]
    [InlineData("/fonts/plex-sans-600.woff2")]
    public async Task Schrift_wird_mitgeliefert(string path)
    {
        // Ohne Internet beim Kunden: die Schrift kommt aus der App selbst (CSP erlaubt nur 'self').
        var r = await _http.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("font/woff2", r.Content.Headers.ContentType?.MediaType);
        Assert.Contains("fonts/plex-sans-400.woff2", await _http.GetStringAsync("/app.css"));
    }

    [Fact]
    public async Task Api_Antworten_werden_nicht_zwischengespeichert()
    {
        var r = await _http.GetAsync("/api/releases");
        Assert.True(r.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public void Datenverzeichnis_ist_nur_fuer_den_Dienst_lesbar()
    {
        if (OperatingSystem.IsWindows()) return; // Unter Windows regelt das eine Zugriffsliste, siehe DataDirTests.
        var mode = File.GetUnixFileMode(app.DataDir);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, mode);
    }
}
