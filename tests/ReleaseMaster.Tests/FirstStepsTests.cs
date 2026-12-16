using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ReleaseMaster.Tests;

/// <summary>«Erste Schritte» auf «Mein Tag»: haken sich selbst ab, lassen sich ausblenden, nur mit den Schritten, die die eigenen Rollen erlauben.</summary>
public sealed class FirstStepsTests
{
    private static async Task<Dictionary<string, bool>> Steps(HttpClient c)
    {
        var d = await c.GetFromJsonAsync<JsonElement>("/api/first-steps");
        return d.GetProperty("steps").EnumerateArray().ToDictionary(x => x.GetProperty("key").GetString()!, x => x.GetProperty("done").GetBoolean());
    }

    [Fact]
    public async Task Neue_Installation_hat_offene_Schritte_die_sich_selbst_abhaken()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        var s = await Steps(admin);
        Assert.False(s["release"]);
        Assert.False(s["benutzer"]);
        Assert.False(s["apps"]);

        await Flow.Release(admin, "Erstes");
        app.As("pruefer", "Prüfer");
        s = await Steps(admin);
        Assert.True(s["release"]);
        Assert.True(s["benutzer"]);
    }

    [Fact]
    public async Task Ausblenden_gilt_und_steht_im_Audit()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        Assert.False((await admin.GetFromJsonAsync<JsonElement>("/api/first-steps")).GetProperty("hidden").GetBoolean());
        (await admin.PostAsync("/api/first-steps/hide", null)).EnsureSuccessStatusCode();
        Assert.True((await admin.GetFromJsonAsync<JsonElement>("/api/first-steps")).GetProperty("hidden").GetBoolean());
        Assert.Contains("Erste Schritte ausgeblendet", await admin.GetStringAsync("/api/audit"));
    }

    [Fact]
    public async Task Autor_sieht_nur_Schritte_ohne_Administrator()
    {
        using var app = new AppFactory();
        var author = app.As("autorin", "Autor");
        var s = await Steps(author);
        Assert.Equal(["kunde", "apps", "release"], s.Keys.ToArray());

        (await author.PostAsync("/api/first-steps/hide", null)).EnsureSuccessStatusCode();
        Assert.True((await author.GetFromJsonAsync<JsonElement>("/api/first-steps")).GetProperty("hidden").GetBoolean());
        Assert.False((await app.Admin().GetFromJsonAsync<JsonElement>("/api/first-steps")).GetProperty("hidden").GetBoolean());
        Assert.Contains("Erste Schritte für sich ausgeblendet", await app.Admin().GetStringAsync("/api/audit"));
    }

    [Fact]
    public async Task Leser_sieht_keine_Schritte_und_kann_nicht_ausblenden()
    {
        using var app = new AppFactory();
        var reader = app.As("leser", "Leser");
        Assert.Empty(await Steps(reader));
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync("/api/first-steps/hide", null)).StatusCode);
    }
}
