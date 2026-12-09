using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ReleaseMaster.Tests;

/// <summary>Start-Seite «Mein Tag»: jede Person sieht, was sie jetzt tun kann, und nur das.</summary>
public sealed class MyDayTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static async Task<List<JsonElement>> Tasks(HttpClient c, long rid) =>
        (await c.GetFromJsonAsync<JsonElement>("/api/me/tasks")).EnumerateArray().Where(t => t.GetProperty("releaseId").GetInt64() == rid).ToList();

    private static string[] Kinds(List<JsonElement> list) => list.Select(t => t.GetProperty("kind").GetString()!).ToArray();

    [Fact]
    public async Task Autorin_sieht_fehlende_Angaben_ihrer_Eintraege()
    {
        var autorin = app.As("md-autorin", "Autor");
        var rid = await Flow.Release(autorin, "Mein Tag A");
        var eid = await Flow.Entry(autorin, rid, new { category = "Neu", title = "Ohne Nachweis" });
        var t = Assert.Single(await Tasks(autorin, rid));
        Assert.Equal("ergaenzen", t.GetProperty("kind").GetString());
        Assert.Equal(eid, t.GetProperty("entryId").GetInt64());
        Assert.Contains("Heat-Ticket", t.GetProperty("what").GetString());
        Assert.Equal("#/eintrag/" + eid, t.GetProperty("href").GetString());
        // Wer nur prüft, hat mit einem Entwurf nichts zu tun.
        Assert.Empty(await Tasks(app.As("md-pruefer", "Prüfer"), rid));
    }

    [Fact]
    public async Task Zweite_Person_sieht_zu_pruefende_Eintraege_die_Autorin_nicht()
    {
        var autorin = app.As("md-schreibt-und-prueft", "Autor", "Prüfer");
        var rid = await Flow.Release(autorin, "Mein Tag B");
        var eid = await Flow.Entry(autorin, rid);
        Assert.Equal(["einreichen"], Kinds(await Tasks(autorin, rid)));
        (await autorin.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" })).EnsureSuccessStatusCode();
        // Vier Augen: die Autorin prüft den eigenen Eintrag nicht.
        Assert.Empty(await Tasks(autorin, rid));
        Assert.Equal(["pruefen"], Kinds(await Tasks(app.As("md-zweite", "Prüfer"), rid)));
    }

    [Fact]
    public async Task Freigeber_sieht_Go_und_danach_Verteilen()
    {
        var (rid, approver) = await Flow.ReadyRelease(app, "Mein Tag C");
        Assert.Contains("go", Kinds(await Tasks(approver, rid)));
        (await approver.PostAsync($"/api/releases/{rid}/approve", null)).EnsureSuccessStatusCode();
        var after = Kinds(await Tasks(approver, rid));
        Assert.DoesNotContain("go", after);
        Assert.Contains("verteilen", after);
        // Leser haben keine Aufgaben.
        Assert.Empty(await Tasks(app.As("md-leser", "Leser"), rid));
    }

    [Fact]
    public async Task Ohne_Anmeldung_keine_Aufgaben() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync("/api/me/tasks")).StatusCode);
}
