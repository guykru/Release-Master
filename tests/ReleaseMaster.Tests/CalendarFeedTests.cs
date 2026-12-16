using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ReleaseMaster.Api;

namespace ReleaseMaster.Tests;

/// <summary>Kalender-Abo (ICS) für Outlook (Optimierung 4).</summary>
public sealed class CalendarFeedTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static async Task<string> NewFeed(HttpClient http)
    {
        var r = await http.PostAsync("/api/calendar/feed", null);
        r.EnsureSuccessStatusCode();
        var url = (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString()!;
        Assert.Matches("/api/calendar/feed/[0-9a-f]{64}\\.ics$", url);
        return new Uri(url).AbsolutePath;
    }

    [Fact]
    public async Task Abo_enthaelt_Releases_Freeze_Fenster_und_Termine()
    {
        var admin = app.Admin();
        var rel = await admin.PostAsJsonAsync("/api/releases", new { name = "Kernbank, Teil 2; neu", customer = "Abo Bank", planned = "2026-12-20" });
        var rid = (await rel.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        (await admin.PostAsJsonAsync("/api/freezes", new { name = "Jahresende Abo", start = "2026-12-24", end = "2027-01-02" })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync("/api/events", new { date = "2026-12-18", title = "CAB-Sitzung Abo" })).EnsureSuccessStatusCode();

        var path = await NewFeed(app.As("abo-leser", "Leser"));
        var r = await app.CreateClient().GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("text/calendar", r.Content.Headers.ContentType?.MediaType);
        var ics = await r.Content.ReadAsStringAsync();
        Assert.StartsWith("BEGIN:VCALENDAR\r\n", ics);
        Assert.EndsWith("END:VCALENDAR\r\n", ics);
        var unfolded = ics.Replace("\r\n ", "");
        Assert.Contains($"UID:release-{rid}@", unfolded);
        Assert.Contains(@"SUMMARY:Release: Kernbank\, Teil 2\; neu · Abo Bank", unfolded);
        Assert.Contains("DTSTART;VALUE=DATE:20261220\r\nDTEND;VALUE=DATE:20261221", unfolded);
        Assert.Contains("SUMMARY:Freeze: Jahresende Abo", unfolded);
        Assert.Contains("DTSTART;VALUE=DATE:20261224\r\nDTEND;VALUE=DATE:20270103", unfolded);
        Assert.Contains("SUMMARY:CAB-Sitzung Abo", unfolded);
        Assert.Contains($"/#/release/{rid}", unfolded);
    }

    [Fact]
    public async Task Neuer_Link_macht_den_alten_ungueltig_und_Beenden_alle()
    {
        var http = app.As("abo-wechsel", "Leser");
        var first = await NewFeed(http);
        var second = await NewFeed(http);
        var anon = app.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync(first)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync(second)).StatusCode);
        Assert.True((await http.GetFromJsonAsync<JsonElement>("/api/calendar/feed")).GetProperty("active").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync("/api/calendar/feed")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync(second)).StatusCode);
        Assert.False((await http.GetFromJsonAsync<JsonElement>("/api/calendar/feed")).GetProperty("active").GetBoolean());
    }

    [Fact]
    public async Task Gesperrtes_Konto_bekommt_nichts_mehr()
    {
        var path = await NewFeed(app.As("abo-gesperrt", "Leser"));
        Assert.Equal(HttpStatusCode.OK, (await app.CreateClient().GetAsync(path)).StatusCode);
        app.Sql("UPDATE users SET active=0 WHERE login='abo-gesperrt'");
        Assert.Equal(HttpStatusCode.NotFound, (await app.CreateClient().GetAsync(path)).StatusCode);
    }

    [Theory]
    [InlineData("/api/calendar/feed/0000000000000000000000000000000000000000000000000000000000000000.ics")]
    [InlineData("/api/calendar/feed/kurz.ics")]
    public async Task Unbekannter_Schluessel_gibt_404(string path)
    {
        Assert.Equal(HttpStatusCode.NotFound, (await app.CreateClient().GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task Link_erzeugen_braucht_Anmeldung()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().PostAsync("/api/calendar/feed", null)).StatusCode);
    }

    [Fact]
    public void Text_wird_nach_RFC_5545_maskiert()
    {
        Assert.Equal(@"a\\b\;c\,d\ne", CalendarFeedApi.Escape("a\\b;c,d\r\ne\u0007"));
    }

    [Fact]
    public void Lange_Zeilen_werden_gefaltet_ohne_Zeichen_zu_zerschneiden()
    {
        var sb = new StringBuilder();
        var line = "SUMMARY:" + string.Concat(Enumerable.Repeat("Zürich ✓ ", 30));
        CalendarFeedApi.Fold(sb, line);
        var text = sb.ToString();
        foreach (var part in text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
            Assert.True(Encoding.UTF8.GetByteCount(part) <= 75, part);
        Assert.Equal(line, text.Replace("\r\n ", "").TrimEnd('\r', '\n'));
    }
}
