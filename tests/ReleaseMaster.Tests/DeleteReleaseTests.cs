using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ReleaseMaster.Tests;

public sealed class DeleteReleaseTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static HttpRequestMessage Del(long id, string confirm) =>
        new(HttpMethod.Delete, $"/api/releases/{id}") { Content = JsonContent.Create(new { confirm }) };

    [Fact]
    public async Task Entwurf_loeschen_mit_Bestaetigung_und_Audit()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Test 0.1");
        var eid = await Flow.Entry(admin, rid);
        await admin.PostAsJsonAsync($"/api/entries/{eid}/comments", new { text = "Kommentar" });
        await Flow.Id(await admin.PostAsJsonAsync($"/api/releases/{rid}/recipients", new { name = "A", email = "a@bank.example", audience = "it" }));

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.SendAsync(Del(rid, "falsch"))).StatusCode);
        (await admin.SendAsync(Del(rid, "Test 0.1"))).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/releases/{rid}")).StatusCode);
        Assert.Equal(0, app.ScalarLong($"SELECT COUNT(*) FROM entries WHERE release_id={rid}"));
        Assert.Equal(0, app.ScalarLong($"SELECT COUNT(*) FROM comments WHERE entry_id={eid}"));
        Assert.Equal(0, app.ScalarLong($"SELECT COUNT(*) FROM recipients WHERE release_id={rid}"));
        Assert.Equal(1, app.ScalarLong($"SELECT COUNT(*) FROM audit WHERE action='Release gelöscht' AND detail LIKE 'Release #{rid} «Test 0.1»%'"));
        Assert.True((await admin.GetFromJsonAsync<JsonElement>("/api/audit/verify")).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Versiegeltes_Release_ist_nicht_loeschbar()
    {
        var (rid, _) = await Flow.SealedRelease(app, "Versiegelt");
        Assert.Equal(HttpStatusCode.Conflict, (await app.Admin().SendAsync(Del(rid, "Versiegelt"))).StatusCode);
        // Auch nach dem Wiederöffnen nicht: es gibt eine versiegelte Fassung.
        (await app.Admin().PutAsJsonAsync($"/api/releases/{rid}/planned", new { planned = "2026-12-18" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await app.Admin().SendAsync(Del(rid, "Versiegelt"))).StatusCode);
        Assert.Equal(1, app.ScalarLong($"SELECT COUNT(*) FROM releases WHERE id={rid}"));
    }

    [Fact]
    public async Task Nur_Autor_oder_Admin_loescht()
    {
        var rid = await Flow.Release(app.Admin(), "Rechte");
        Assert.Equal(HttpStatusCode.Forbidden, (await app.As("del-leser", "Leser").SendAsync(Del(rid, "Rechte"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.As("del-pruefer", "Prüfer", "Freigeber").SendAsync(Del(rid, "Rechte"))).StatusCode);
        (await app.As("del-autor", "Autor").SendAsync(Del(rid, "Rechte"))).EnsureSuccessStatusCode();
        var rid2 = await Flow.Release(app.Admin(), "Rechte Admin");
        (await app.As("del-admin", "Administrator").SendAsync(Del(rid2, "Rechte Admin"))).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Liste_meldet_loeschbar_nach_Serverregel()
    {
        var draft = await Flow.Release(app.Admin(), "Liste Entwurf");
        var (sealedId, _) = await Flow.SealedRelease(app, "Liste Versiegelt");
        var rows = await app.Admin().GetFromJsonAsync<JsonElement>("/api/releases");
        JsonElement Row(long id) => rows.EnumerateArray().First(x => x.GetProperty("id").GetInt64() == id);
        Assert.True(Row(draft).GetProperty("deletable").GetBoolean());
        Assert.False(Row(sealedId).GetProperty("deletable").GetBoolean());
        Assert.True(Row(sealedId).GetProperty("hasSeal").GetBoolean());
    }
}
