using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Pflichtfelder vorfüllen: aus Heat, Applikationsliste und früheren Einträgen, nach Regeln und ohne KI.</summary>
public sealed class PrefillRuleTests
{
    [Theory]
    [InlineData("Backout tested: Yes", "Getestet")]
    [InlineData("Rückfall getestet am 1.12.", "Getestet")]
    [InlineData("Restore aus Backup, nicht getestet", "Beschrieben, nicht getestet")]
    [InlineData("Not possible", "Nicht möglich")]
    [InlineData("Jahresplan beachten", "Beschrieben, nicht getestet")]
    [InlineData("", null)]
    public void Rollback(string v, string? expected) => Assert.Equal(expected, Prefill.RollbackOf(v));

    [Theory]
    [InlineData("Medium", "Mittel")]
    [InlineData("3 - High", "Hoch")]
    [InlineData("Low", "Gering")]
    [InlineData("Lower bound", null)]
    public void Auswirkung(string v, string? expected) => Assert.Equal(expected, Prefill.ImpactOf(v));

    [Theory]
    [InlineData("None", "Keine")]
    [InlineData("0 min", "Keine")]
    [InlineData("15 Minuten", "Unter 30 Minuten")]
    [InlineData("45 min", "Über 30 Minuten")]
    [InlineData("2h", "Über 30 Minuten")]
    [InlineData("unklar", null)]
    public void Unterbrechung(string v, string? expected) => Assert.Equal(expected, Prefill.DowntimeOf(v));

    [Theory]
    [InlineData("Security Patch", "Sicherheit")]
    [InlineData("Normal Change, Feature", "Neu")]
    [InlineData("Bugfix", null)]
    [InlineData("Bug", "Fehlerbehebung")]
    public void Kategorie(string v, string? expected) => Assert.Equal(expected, Prefill.CategoryOf(v));
}

public sealed class PrefillApiTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    private static Dictionary<string, (string Value, string Source, string From)> Map(JsonElement r) =>
        r.GetProperty("proposals").EnumerateArray().ToDictionary(p => p.GetProperty("field").GetString()!,
            p => (p.GetProperty("value").GetString()!, p.GetProperty("source").GetString()!, p.GetProperty("from").GetString()!));

    [Fact]
    public async Task Aus_Heat_Change_nur_leere_Felder_nichts_gespeichert()
    {
        var admin = _app.Admin();
        _app.Sql("""
            INSERT INTO heat_changes(number, status, subject, source, fetched_at, extra) VALUES('4711','Approved','Zahlungsfreigabe','Export','2026-12-01',
            '{"Description":"Zwei Personen geben frei.","Owner":"S. Brunner","Test Plan":"TP-2211","Backout Plan":"Backout tested: Yes","Risk Level":"Medium","Downtime":"None","Change Type":"Feature"}')
            """);
        var rid = await Flow.Release(admin, "Vorfüllen", "2027-03-01");
        var eid = await Flow.Entry(admin, rid, new { category = "Neu", title = "Zahlungen", reference = "CHG 4711" });
        var r = await (await admin.PostAsJsonAsync($"/api/entries/{eid}/prefill", new { fields = new { title = "Zahlungen", reference = "CHG 4711", owner = "Ich selbst" } }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var p = Map(r);
        Assert.Equal("Zwei Personen geben frei.", p["description"].Value);
        Assert.Equal("TP-2211", p["testEvidence"].Value);
        Assert.Equal("Getestet", p["rollback"].Value);
        Assert.Equal("Regel", p["rollback"].Source);
        Assert.Contains("Backout Plan", p["rollback"].From);
        Assert.Equal("Mittel", p["impactLevel"].Value);
        Assert.Equal("Keine", p["downtime"].Value);
        Assert.Equal("Neu", p["category"].Value);
        // Ausgefüllte Felder bleiben, wie sie sind.
        Assert.False(p.ContainsKey("owner"));
        Assert.False(p.ContainsKey("title"));
        Assert.Equal("", (await admin.GetFromJsonAsync<JsonElement>($"/api/entries/{eid}")).GetProperty("testEvidence").GetString());
    }

    [Fact]
    public async Task Fruehere_Eintraege_und_Applikationsliste_aber_nie_Testnachweis_oder_Rollback()
    {
        var admin = _app.Admin();
        _app.Sql("INSERT INTO applications(name, customer, owner) VALUES('E-Banking', 'Musterbank AG', 'A. Keller')");
        var old = await Flow.Release(admin, "Alt", "2026-11-01");
        await Flow.Entry(admin, old, new { category = "Sicherheit", title = "Login", impact = "E-Banking", owner = "B. Frei", downtime = "Unter 30 Minuten",
            impactLevel = "Hoch", testEvidence = "Alter Test", rollback = "Getestet" });
        var rid = await Flow.Release(admin, "Neu", "2027-03-01");
        var eid = await Flow.Entry(admin, rid, new { category = "Neu", title = "Login 2" });
        var p = Map(await (await admin.PostAsJsonAsync($"/api/entries/{eid}/prefill", new { fields = new { impact = "E-Banking" } })).Content.ReadFromJsonAsync<JsonElement>());
        Assert.Equal("A. Keller", p["owner"].Value);
        Assert.Contains("Applikationsliste", p["owner"].From);
        Assert.Equal("Unter 30 Minuten", p["downtime"].Value);
        Assert.Contains("Release Alt", p["downtime"].From);
        Assert.False(p.ContainsKey("testEvidence"));
        Assert.False(p.ContainsKey("rollback"));
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.As("leser", "Leser").PostAsJsonAsync($"/api/entries/{eid}/prefill", new { })).StatusCode);
    }

    [Fact]
    public async Task Release_Vorschlag_ausserhalb_Freeze_am_Wartungstag_ohne_Doppelbelegung()
    {
        var admin = _app.Admin();
        var from = DateTime.Now.Date.AddDays(1);
        (await admin.PostAsJsonAsync("/api/freezes", new { name = "Sperre", start = from.ToString("yyyy-MM-dd"), end = from.AddDays(20).ToString("yyyy-MM-dd") })).EnsureSuccessStatusCode();
        var r = await admin.GetFromJsonAsync<JsonElement>("/api/releases/prefill?customer=Musterbank%20AG");
        var day = DateOnly.Parse(r.GetProperty("planned").GetString()!);
        Assert.Equal(DayOfWeek.Saturday, day.DayOfWeek);
        Assert.True(day.ToDateTime(TimeOnly.MinValue) > from.AddDays(20));
        Assert.Equal("Musterbank " + day.ToString("yyyy.MM"), r.GetProperty("name").GetString());
        // Am gleichen Tag schon ein Release dieses Kunden: eine Woche später.
        await Flow.Release(admin, "Belegt", day.ToString("yyyy-MM-dd"));
        var r2 = await admin.GetFromJsonAsync<JsonElement>("/api/releases/prefill?customer=musterbank ag");
        Assert.Equal(day.AddDays(7).ToString("yyyy-MM-dd"), r2.GetProperty("planned").GetString());
    }

    [Fact]
    public async Task Vorschlag_Fachtext_mit_ungespeicherten_Werten_maskiert()
    {
        using var model = new FakeModel();
        var admin = _app.Admin();
        (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Assistant:Url"] = model.Url, ["Assistant:Model"] = "llama3.1" })).EnsureSuccessStatusCode();
        var rid = await Flow.Release(admin, "Texte", "2027-03-01");
        var eid = await Flow.Entry(admin, rid, new { category = "Neu", title = "Alt" });
        model.Answer = "Neu geht es schneller.";
        var r = await admin.PostAsJsonAsync($"/api/entries/{eid}/suggest", new { audience = "fach", title = "Schneller Login", description = "Admin hat es beschleunigt." });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("Schneller Login", model.LastBody);
        Assert.DoesNotContain("Admin hat", model.LastBody);
        Assert.Equal("Alt", (await admin.GetFromJsonAsync<JsonElement>($"/api/entries/{eid}")).GetProperty("title").GetString());
    }
}
