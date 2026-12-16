using System.Net;
using System.Text.RegularExpressions;

namespace ReleaseMaster.Tests;

/// <summary>Versionsstempel und langes Caching für die Oberfläche, Komprimierung von API-Antworten (Optimierung 1).</summary>
public sealed class CachingTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Theory]
    [InlineData("/")]
    [InlineData("/index.html")]
    [InlineData("/empfang.html")]
    [InlineData("/pruefung.html")]
    public async Task Seiten_laden_Skripte_und_Stile_mit_Stempel_und_werden_nie_zwischengespeichert(string page)
    {
        var r = await app.CreateClient().GetAsync(page);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("text/html", r.Content.Headers.ContentType?.MediaType);
        Assert.True(r.Headers.CacheControl?.NoCache);
        var html = await r.Content.ReadAsStringAsync();
        Assert.Matches("href=\"app\\.css\\?v=[0-9a-f]{12}\"", html);
        Assert.DoesNotMatch("src=\"[^\"]+\\.js\"", html);
        Assert.Matches("src=\"[^\"]+\\.js\\?v=[0-9a-f]{12}\"", html);
        // Favicons und Logos bleiben, wie sie sind.
        Assert.Contains("href=\"favicon.svg\"", html);
    }

    [Fact]
    public async Task Gestempelte_Datei_wird_ein_Jahr_behalten()
    {
        var http = app.CreateClient();
        var html = await http.GetStringAsync("/");
        var src = Regex.Match(html, "src=\"(js/99-start\\.js\\?v=[0-9a-f]+)\"").Groups[1].Value;
        Assert.NotEmpty(src);
        var r = await http.GetAsync("/" + src);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(TimeSpan.FromDays(365), r.Headers.CacheControl?.MaxAge);
        Assert.Contains("immutable", r.Headers.CacheControl?.ToString());
    }

    [Theory]
    [InlineData("/js/99-start.js")]
    [InlineData("/js/99-start.js?v=000000000000")]
    [InlineData("/app.css")]
    [InlineData("/favicon.svg")]
    public async Task Ohne_passenden_Stempel_fragt_der_Browser_jedes_Mal_nach(string path)
    {
        // Ein alter oder falscher Stempel darf nie lange behalten werden, sonst bliebe nach einem Update alter Code liegen.
        var r = await app.CreateClient().GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.True(r.Headers.CacheControl?.NoCache);
        Assert.Null(r.Headers.CacheControl?.MaxAge);
    }

    [Fact]
    public async Task Api_Antwort_wird_fuer_die_eigene_Oberflaeche_komprimiert()
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/releases");
        req.Headers.Add("Accept-Encoding", "gzip, br");
        req.Headers.Add("Sec-Fetch-Site", "same-origin");
        var r = await app.Admin().SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.NotEmpty(r.Content.Headers.ContentEncoding);
        Assert.True(r.Headers.CacheControl?.NoStore);
    }

    [Theory]
    [InlineData("cross-site")]
    [InlineData("same-site")]
    [InlineData(null)]
    public async Task Api_Antwort_bleibt_unkomprimiert_wenn_eine_fremde_Seite_fragen_koennte(string? site)
    {
        // BREACH: Nur was die eigene Oberfläche abruft, wird komprimiert. Fehlt die Angabe (alter Browser, Skript), auch nicht.
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/releases");
        req.Headers.Add("Accept-Encoding", "gzip, br");
        if (site is not null) req.Headers.Add("Sec-Fetch-Site", site);
        var r = await app.Admin().SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Empty(r.Content.Headers.ContentEncoding);
    }

    [Fact]
    public async Task Skripte_werden_komprimiert()
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/js/01-grundlagen.js");
        req.Headers.Add("Accept-Encoding", "gzip");
        var r = await app.CreateClient().SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("gzip", r.Content.Headers.ContentEncoding);
    }

    [Fact]
    public void Stempel_haengt_nur_an_eigene_Skripte_und_Stile()
    {
        var env = (Microsoft.AspNetCore.Hosting.IWebHostEnvironment)app.Services.GetService(typeof(Microsoft.AspNetCore.Hosting.IWebHostEnvironment))!;
        var s = new AssetStamp(env.WebRootFileProvider);
        var html = s.Rewrite("<link href=\"app.css\"><script src=\"https://cdn.example/x.js\"></script><script src=\"fehlt.js\"></script><a href=\"logo.svg\">");
        Assert.Matches("href=\"app\\.css\\?v=[0-9a-f]{12}\"", html);
        Assert.Contains("src=\"https://cdn.example/x.js\"", html);
        Assert.Contains("src=\"fehlt.js\"", html);
        Assert.Contains("href=\"logo.svg\"", html);
    }
}
