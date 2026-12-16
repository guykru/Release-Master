using System.Net;
using System.Net.Http.Json;
using ReleaseMaster.Api;

namespace ReleaseMaster.Tests;

/// <summary>Skriptfehler im Browser landen im Serverprotokoll (Optimierung 9).</summary>
public sealed class ClientErrorTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Angemeldeter_Benutzer_kann_einen_Fehler_melden()
    {
        var r = await app.As("fehlermelder", "Leser").PostAsJsonAsync("/api/client-error",
            new { message = "TypeError: x is undefined", stack = "at f (js/07-cockpit.js:12:3)", page = "#/release/1", source = "Seite cockpit" });
        Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
    }

    [Fact]
    public async Task Ohne_Anmeldung_wird_nichts_angenommen()
    {
        var r = await app.CreateClient().PostAsJsonAsync("/api/client-error", new { message = "x" });
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
    }

    [Fact]
    public async Task Leere_Meldung_wird_abgelehnt()
    {
        var r = await app.As("fehlerleer", "Leser").PostAsJsonAsync("/api/client-error", new { message = " " });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task Viele_Meldungen_werden_gebremst()
    {
        var http = app.As("fehlerflut", "Leser");
        for (var i = 0; i < ClientErrorApi.Limit; i++)
            Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsJsonAsync("/api/client-error", new { message = "Fehler " + i })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await http.PostAsJsonAsync("/api/client-error", new { message = "noch einer" })).StatusCode);
    }

    [Fact]
    public void Zeitfenster_beginnt_nach_zehn_Minuten_neu()
    {
        var t = new DateTime(2026, 12, 16, 8, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < ClientErrorApi.Limit; i++) Assert.True(ClientErrorApi.Allow("fenster", t));
        Assert.False(ClientErrorApi.Allow("fenster", t.AddMinutes(9)));
        Assert.True(ClientErrorApi.Allow("fenster", t.AddMinutes(11)));
    }

    [Fact]
    public void Meldung_kann_keine_eigenen_Protokollzeilen_erzeugen()
    {
        var s = ClientErrorApi.Clean("Zeile 1\r\nwarn: gefälscht\u2028x\u0000y", 100);
        Assert.DoesNotContain('\n', s);
        Assert.DoesNotContain('\r', s);
        Assert.DoesNotContain('\u2028', s);
        Assert.DoesNotContain('\0', s);
        Assert.Contains("⏎", s);
    }

    [Fact]
    public void Lange_Meldungen_werden_gekuerzt()
    {
        var s = ClientErrorApi.Clean(new string('a', 2000), ClientErrorApi.MaxMessage);
        Assert.True(s.Length <= ClientErrorApi.MaxMessage + 1);
        Assert.EndsWith("…", s);
    }

    [Fact]
    public async Task Oberflaeche_meldet_Skriptfehler_an_den_Server()
    {
        var js = await Frontend.AppJs(app.CreateClient());
        Assert.Contains("'/api/client-error'", js);
        Assert.Contains("window.addEventListener('error'", js);
    }
}
