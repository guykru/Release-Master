using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

public sealed class KpiRuleTests
{
    private static readonly DateOnly Today = new(2026, 12, 15);

    private static KpiRelease R(long id, string go, string result = "", int moves = 0, string? created = null, string customer = "Musterbank AG") =>
        new(id, "R" + id, customer, go, created is null ? null : DateOnly.Parse(created), DateOnly.Parse(go), moves, moves * 7, 0, result, false);

    [Fact]
    public void Vier_Zahlen()
    {
        var list = new[]
        {
            R(1, "2026-03-01", Kpi.Success, created: "2026-02-10"),  // 19 Tage
            R(2, "2026-06-01", Kpi.Success, created: "2026-05-20"),  // 12 Tage
            R(3, "2026-09-01", Kpi.Problems, moves: 1, created: "2026-08-01"), // 31 Tage
            R(4, "2026-10-01", Kpi.RolledBack),
            R(5, "2026-12-01"),
        };
        var n = Kpi.Numbers(list);
        Assert.Equal(5, n.Base);
        Assert.Equal(4, n.Reviewed);
        Assert.Equal(50, n.SuccessPct);     // 2 von 4 Nachbetrachtungen
        Assert.Equal(80, n.PunctualPct);    // 4 von 5 nach dem Go nicht verschoben
        Assert.Equal(19, n.MedianLead);     // ohne bekannte Anlage zählt ein Release nicht mit
        Assert.Equal(1, n.RolledBack);
    }

    [Fact]
    public void Ohne_Daten_keine_Prozente()
    {
        var n = Kpi.Numbers([]);
        Assert.Null(n.SuccessPct);
        Assert.Null(n.PunctualPct);
        Assert.Null(n.MedianLead);
    }

    [Fact]
    public void Median_bei_gerader_Anzahl() => Assert.Equal(15, Kpi.Median([10, 20, 12, 18]));

    [Fact]
    public void Zeitraum_und_Vergleich()
    {
        var p = Kpi.Period("12m", Today);
        Assert.Equal(new DateOnly(2025, 12, 16), p.From);
        Assert.Equal(Today, p.To);
        Assert.Equal(new DateOnly(2024, 12, 16), p.PrevFrom);
        Assert.Equal(new DateOnly(2025, 12, 15), p.PrevTo);
        var y = Kpi.Period("jahr", Today);
        Assert.Equal(new DateOnly(2026, 1, 1), y.From);
        Assert.Equal(new DateOnly(2025, 12, 15), y.PrevTo);
        Assert.Equal("12m", Kpi.Period("unsinn", Today).Key);
    }

    [Fact]
    public void Filter_nach_Kunde_und_Go_Datum()
    {
        var list = new[] { R(1, "2026-03-01"), R(2, "2025-03-01"), R(3, "2026-05-01", customer: "Beispiel AG") };
        Assert.Equal([1L, 3L], Kpi.In(list, new(2025, 12, 16), Today, "").Select(r => r.Id));
        Assert.Equal([3L], Kpi.In(list, new(2025, 12, 16), Today, "Beispiel AG").Select(r => r.Id));
    }

    [Fact]
    public void Quartale_mit_Median()
    {
        var q = Kpi.Quarters([R(1, "2026-11-01", created: "2026-10-22"), R(2, "2026-04-02", created: "2026-03-01")], Today, "");
        Assert.Equal(["Q3 25", "Q4 25", "Q1 26", "Q2 26", "Q3 26", "Q4 26"], q.Select(x => x.Label));
        Assert.Equal(10, q[5].Median);
        Assert.Equal(32, q[3].Median);
        Assert.Null(q[4].Median);
    }

    [Fact]
    public void Texte_fuer_Tabelle_und_Export()
    {
        Assert.Equal("nein", Kpi.Moved(R(1, "2026-03-01")));
        Assert.Equal("1× (+7 Tage)", Kpi.Moved(R(1, "2026-03-01", moves: 1)));
        Assert.Equal("Nachbetrachtung offen", Kpi.ResultText(R(1, "2026-03-01")));
        Assert.Equal("Oktober", Kpi.Month("2026-10-17"));
        Assert.Equal("–", Kpi.Lead(null));
    }
}

public sealed class KpiTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Zahlen_aus_Go_Nachbetrachtung_und_Audit()
    {
        var (rid, approver) = await Flow.SealedRelease(_app, "Kennzahl 1");
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        var k = await approver.GetFromJsonAsync<JsonElement>("/api/kpi");
        var now = k.GetProperty("now");
        Assert.Equal(1, now.GetProperty("base").GetInt32());
        Assert.Equal(100, now.GetProperty("successPct").GetInt32());
        Assert.Equal(100, now.GetProperty("punctualPct").GetInt32());
        Assert.Equal(0, now.GetProperty("medianLead").GetInt32()); // angelegt und freigegeben am selben Testtag
        var row = Assert.Single(k.GetProperty("rows").EnumerateArray());
        Assert.Equal(rid, row.GetProperty("id").GetInt64());
        Assert.Equal("nein", row.GetProperty("moved").GetString());
        Assert.Equal(6, k.GetProperty("quarters").GetArrayLength());
    }

    [Fact]
    public async Task Verschiebung_nach_dem_Go_kostet_Termintreue()
    {
        var (rid, approver) = await Flow.SealedRelease(_app, "Kennzahl 2");
        (await _app.Admin().PutAsJsonAsync($"/api/releases/{rid}/planned", new { planned = "2026-12-23" })).EnsureSuccessStatusCode();
        var k = await approver.GetFromJsonAsync<JsonElement>("/api/kpi");
        Assert.Equal(0, k.GetProperty("now").GetProperty("punctualPct").GetInt32());
        Assert.Equal("1× (+4 Tage)", k.GetProperty("rows")[0].GetProperty("moved").GetString());
    }

    [Fact]
    public async Task Verschiebung_vor_dem_Go_zaehlt_nicht()
    {
        var admin = _app.Admin();
        var rid = await Flow.Release(admin, "Kennzahl 3");
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/planned", new { planned = "2026-12-22" })).EnsureSuccessStatusCode();
        var eid = await Flow.Entry(admin, rid);
        (await admin.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" })).EnsureSuccessStatusCode();
        var approver = _app.As("freigeber", "Prüfer", "Freigeber");
        (await approver.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben" })).EnsureSuccessStatusCode();
        (await approver.PostAsync($"/api/releases/{rid}/approve", null)).EnsureSuccessStatusCode();
        var k = await approver.GetFromJsonAsync<JsonElement>("/api/kpi");
        Assert.Equal(100, k.GetProperty("now").GetProperty("punctualPct").GetInt32());
    }

    [Fact]
    public async Task Nur_fuer_Freigeber_und_Administratoren()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.As("leser", "Leser").GetAsync("/api/kpi")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.As("pruefer", "Prüfer").GetAsync("/api/kpi")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _app.Admin().GetAsync("/api/kpi")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _app.As("freigeber", "Freigeber").GetAsync("/api/kpi?period=6m")).StatusCode);
    }

    [Fact]
    public async Task Export_als_Excel_und_PDF_mit_Audit()
    {
        await Flow.SealedRelease(_app, "Kennzahl 4");
        var admin = _app.Admin();
        var x = await admin.GetAsync("/api/kpi/export?format=xlsx");
        x.EnsureSuccessStatusCode();
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", x.Content.Headers.ContentType?.MediaType);
        var p = await admin.GetAsync("/api/kpi/export?format=pdf&period=jahr");
        p.EnsureSuccessStatusCode();
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(await p.Content.ReadAsByteArrayAsync(), 0, 4));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/kpi/export?format=csv")).StatusCode);
        var cross = new HttpRequestMessage(HttpMethod.Get, "/api/kpi/export?format=xlsx");
        cross.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.SendAsync(cross)).StatusCode);
        Assert.Contains("Kennzahlen exportiert", await admin.GetStringAsync("/api/audit"));
    }
}
