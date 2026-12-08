using System.Net;

namespace ReleaseMaster.Tests;

/// <summary>Logo und Favicon müssen ohne Anmeldung erreichbar sein (Anmeldeseite, Browser-Tab).</summary>
public sealed class LogoTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Theory]
    [InlineData("/favicon.svg", "image/svg+xml")]
    [InlineData("/favicon.ico", "image/x-icon")]
    [InlineData("/apple-touch-icon.png", "image/png")]
    [InlineData("/logo.svg", "image/svg+xml")]
    [InlineData("/logo-negativ.svg", "image/svg+xml")]
    public async Task Logodatei_wird_ohne_Anmeldung_ausgeliefert(string path, string type)
    {
        var r = await app.CreateClient().GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(type, r.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Startseite_verweist_auf_Favicon()
    {
        var html = await app.CreateClient().GetStringAsync("/");
        Assert.Contains("href=\"favicon.svg\"", html);
        Assert.Contains("href=\"favicon.ico\"", html);
        Assert.Contains("href=\"apple-touch-icon.png\"", html);
    }

    [Fact]
    public async Task Kopfzeile_zeigt_das_Logo()
    {
        var js = await app.CreateClient().GetStringAsync("/app.js");
        Assert.Contains("logo-negativ.svg", js);
    }

    [Theory]
    [InlineData("/favicon.svg")]
    [InlineData("/logo.svg")]
    [InlineData("/logo-negativ.svg")]
    public async Task Logo_braucht_keine_eingebetteten_Stile(string path)
    {
        // Die Content-Security-Policy der App sperrt eingebettete Stile, auch in SVG-Dateien.
        var svg = await app.CreateClient().GetStringAsync(path);
        Assert.DoesNotContain("<style", svg);
        Assert.DoesNotContain("var(--", svg);
    }
}
