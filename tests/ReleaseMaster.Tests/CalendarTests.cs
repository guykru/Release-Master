using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

public sealed class ConflictTests
{
    private static readonly DateOnly Sa19 = new(2026, 12, 19), Di22 = new(2026, 12, 22);

    [Fact]
    public void Konflikt_im_Freeze()
    {
        var c = Conflicts.Check(Di22, "Bank", 1, [("2026-12-21", "2027-01-04", "Jahresende")], [], [], ["Sa"]);
        Assert.Contains(c, x => !x.Ok && x.Text.Contains("Jahresende"));
    }

    [Fact]
    public void Konflikt_mit_anderem_Release_gleicher_Kunde_gleicher_Tag()
    {
        var c = Conflicts.Check(Sa19, "Bank", 1, [], [(2, "E-Banking 2026.12b", "Bank", "2026-12-19"), (3, "Fremd", "Andere", "2026-12-19")], [], ["Sa"]);
        Assert.Single(c, x => !x.Ok);
        Assert.Contains(c, x => !x.Ok && x.Text.Contains("E-Banking 2026.12b"));
    }

    [Fact]
    public void Eigenes_Release_ist_kein_Konflikt() =>
        Assert.All(Conflicts.Check(Sa19, "Bank", 1, [], [(1, "Selbst", "Bank", "2026-12-19")], [], ["Sa"]), x => Assert.True(x.Ok, x.Text));

    [Fact]
    public void Kein_Wartungstag_meldet_Hinweis()
    {
        var c = Conflicts.Check(Di22, "Bank", 1, [], [], [], ["Sa"]);
        Assert.Contains(c, x => !x.Ok && x.Text.Contains("Wartung"));
        Assert.Contains(Conflicts.Check(Sa19, "Bank", 1, [], [], [], ["Sa"]), x => x.Ok && x.Text.Contains("Wartung"));
    }

    [Fact]
    public void Termin_am_selben_Tag()
    {
        var c = Conflicts.Check(Sa19, "Bank", 1, [], [], [("2026-12-19", "CAB-Sitzung")], ["Sa"]);
        Assert.Contains(c, x => !x.Ok && x.Text.Contains("CAB-Sitzung"));
    }
}

public sealed class CalendarTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Verschieben_nach_Go_oeffnet_Release_wieder()
    {
        var (rid, _) = await Flow.SealedRelease(app, "Verschieben nach Go");
        (await app.Admin().PutAsJsonAsync($"/api/releases/{rid}/planned", new { planned = "2026-12-22" })).EnsureSuccessStatusCode();
        var r = await app.Admin().GetFromJsonAsync<JsonElement>($"/api/releases/{rid}");
        Assert.Equal("Entwurf", r.GetProperty("release").GetProperty("status").GetString());
        Assert.Equal(1, app.ScalarLong($"SELECT COUNT(*) FROM audit WHERE action='Release wieder geöffnet' AND detail LIKE 'Release #{rid},%'"));
    }

    [Fact]
    public async Task Freeze_anlegen_nur_Admin()
    {
        var autor = app.As("kal-autor", "Autor");
        var body = new { name = "Jahresende", start = "2026-12-21", end = "2027-01-04" };
        Assert.Equal(HttpStatusCode.Forbidden, (await autor.PostAsJsonAsync("/api/freezes", body)).StatusCode);
        var id = await Flow.Id(await app.Admin().PostAsJsonAsync("/api/freezes", body));
        Assert.Contains(await autor.GetFromJsonAsync<JsonElement[]>("/api/freezes"), f => f.GetProperty("id").GetInt64() == id);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Admin().PostAsJsonAsync("/api/freezes", new { name = "x", start = "2027-01-05", end = "2027-01-01" })).StatusCode);
        (await app.Admin().DeleteAsync($"/api/freezes/{id}")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Monat_enthaelt_Releases_Freeze_und_Termine()
    {
        var admin = app.Admin();
        await Flow.Release(admin, "Kalender-Release", "2027-02-13");
        await Flow.Id(await admin.PostAsJsonAsync("/api/freezes", new { name = "Fasnacht", start = "2027-02-15", end = "2027-02-17" }));
        await Flow.Id(await admin.PostAsJsonAsync("/api/events", new { date = "2027-02-10", title = "CAB" }));
        var m = await admin.GetFromJsonAsync<JsonElement>("/api/calendar?month=2027-02");
        var days = m.GetProperty("days").EnumerateArray().ToList();
        Assert.Equal(28, days.Count);
        Assert.Contains(days[12].GetProperty("events").EnumerateArray(), e => e.GetProperty("title").GetString() == "Kalender-Release");
        Assert.Equal("Fasnacht", days[15].GetProperty("freeze").GetString());
        Assert.Contains(days[9].GetProperty("events").EnumerateArray(), e => e.GetProperty("title").GetString() == "CAB");
        Assert.True(days[12].GetProperty("maintenance").GetBoolean()); // 13.02.2027 ist ein Samstag
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/calendar?month=kaputt")).StatusCode);
    }

    [Fact]
    public async Task Release_verschieben_und_Konflikte_pruefen()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Verschieben", "");
        var c = await admin.GetFromJsonAsync<JsonElement[]>($"/api/releases/{rid}/conflicts?date=2026-12-19");
        Assert.NotEmpty(c);
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/planned", new { planned = "2026-12-19" })).EnsureSuccessStatusCode();
        var r = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}");
        Assert.Equal("2026-12-19", r.GetProperty("release").GetProperty("planned").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/releases/{rid}/planned", new { planned = "19.12.2026" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.As("kal-leser", "Leser").PutAsJsonAsync($"/api/releases/{rid}/planned", new { planned = "2026-12-20" })).StatusCode);
    }
}
