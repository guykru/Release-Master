using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ReleaseMaster.Tests;

/// <summary>Archivierte Releases löschen: nur Administrierende, Vier-Augen, Siegel-Kette und Audit-Trail bleiben prüfbar.</summary>
public sealed class ArchiveDeleteTests(AppFactory app) : IClassFixture<AppFactory>
{
    private async Task<long> Archived(string name)
    {
        var (rid, approver) = await Flow.SealedRelease(app, name);
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        (await approver.PostAsync($"/api/releases/{rid}/archive", null)).EnsureSuccessStatusCode();
        return rid;
    }

    private static Task<HttpResponseMessage> Request(HttpClient c, long rid, string confirm, string reason = "Testrelease, versehentlich angelegt") =>
        c.PostAsJsonAsync($"/api/releases/{rid}/delete-request", new { confirm, reason });

    private static Task<HttpResponseMessage> Confirm(HttpClient c, long rid, string confirm) =>
        c.PostAsJsonAsync($"/api/releases/{rid}/delete-confirm", new { confirm });

    [Fact]
    public async Task Vier_Augen_loescht_und_Ketten_bleiben_pruefbar()
    {
        var admin = app.Admin();
        var second = app.As("admin2", "Administrator");
        var rid = await Archived("Alt 1.0");
        var sealId = app.ScalarLong($"SELECT id FROM seals WHERE release_id={rid}");

        // Prüfungen vor dem Antrag: Name, Grund, nur Administrierende.
        Assert.Equal(HttpStatusCode.BadRequest, (await Request(admin, rid, "falsch")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Request(admin, rid, "Alt 1.0", "kurz")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Request(app.As("ad-autor", "Autor", "Freigeber"), rid, "Alt 1.0")).StatusCode);
        // Der alte Weg bleibt zu.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/releases/{rid}") { Content = JsonContent.Create(new { confirm = "Alt 1.0" }) })).StatusCode);

        var r = await (await Request(admin, rid, "Alt 1.0")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(r.GetProperty("deleted").GetBoolean());
        Assert.Equal(1, app.ScalarLong($"SELECT COUNT(*) FROM releases WHERE id={rid}"));
        var cockpit = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/cockpit");
        Assert.Equal("admin", cockpit.GetProperty("deleteRequest").GetProperty("by").GetString());

        // Wer beantragt hat, bestätigt nicht selbst. Ein zweiter Antrag geht nicht.
        Assert.Equal(HttpStatusCode.Forbidden, (await Confirm(admin, rid, "Alt 1.0")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Request(second, rid, "Alt 1.0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Confirm(second, rid, "falsch")).StatusCode);
        (await Confirm(second, rid, "Alt 1.0")).EnsureSuccessStatusCode();

        Assert.Equal(0, app.ScalarLong($"SELECT COUNT(*) FROM releases WHERE id={rid}"));
        Assert.Equal(0, app.ScalarLong($"SELECT COUNT(*) FROM seals WHERE release_id={rid}"));
        Assert.Equal(0, app.ScalarLong($"SELECT COUNT(*) FROM entries WHERE release_id={rid}"));
        Assert.Equal(1, app.ScalarLong($"SELECT COUNT(*) FROM seal_tombstones WHERE seal_id={sealId} AND requested_by='admin' AND deleted_by='admin2'"));
        Assert.Equal(1, app.ScalarLong("SELECT COUNT(*) FROM audit WHERE action='Archiviertes Release gelöscht' AND detail LIKE '%beantragt von admin, bestätigt von admin2%'"));

        // Nach der Lücke: eine neue Fassung hängt am Platzhalter, alle Ketten sind lückenlos.
        var rid2 = (await Flow.SealedRelease(app, "Neu 2.0")).Rid;
        var seal2 = app.ScalarLong($"SELECT id FROM seals WHERE release_id={rid2}");
        Assert.True((await admin.GetFromJsonAsync<JsonElement>($"/api/archive/{seal2}/verify")).GetProperty("ok").GetBoolean());
        Assert.True((await admin.GetFromJsonAsync<JsonElement>("/api/audit/verify")).GetProperty("ok").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/archive/{sealId}/verify")).StatusCode);
        var archive = await admin.GetFromJsonAsync<JsonElement>("/api/archive");
        Assert.Contains(archive.EnumerateArray(), x => x.GetProperty("id").GetInt64() == sealId && x.GetProperty("deletedAt").GetString()!.Length > 0);
    }

    [Fact]
    public async Task Antrag_zurueckziehen_und_Sperren_bleiben()
    {
        var admin = app.Admin();
        var other = app.As("admin3", "Administrator");
        var rid = await Archived("Bleibt 1.0");
        (await Request(admin, rid, "Bleibt 1.0")).EnsureSuccessStatusCode();
        (await other.DeleteAsync($"/api/releases/{rid}/delete-request")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await Confirm(other, rid, "Bleibt 1.0")).StatusCode);
        Assert.Equal(1, app.ScalarLong("SELECT COUNT(*) FROM audit WHERE action='Löschung archiviertes Release abgelehnt'"));
        Assert.Equal(1, app.ScalarLong($"SELECT COUNT(*) FROM seals WHERE release_id={rid}"));

        // Direkt in der Datei: ohne Platzhalter lässt sich keine Fassung löschen, Platzhalter sind unveränderlich.
        Assert.ThrowsAny<Exception>(() => app.Sql($"DELETE FROM seals WHERE release_id={rid}"));

        // Nicht archiviert: dieser Weg ist zu.
        var (open, _) = await Flow.SealedRelease(app, "Offen 1.0");
        Assert.Equal(HttpStatusCode.Conflict, (await Request(admin, open, "Offen 1.0")).StatusCode);
    }

    [Fact]
    public async Task Wieder_geoeffneter_Entwurf_mit_Siegel_ist_per_Vier_Augen_loeschbar()
    {
        var (rid, _) = await Flow.SealedRelease(app, "Reopen 1.0");
        // Freigegeben und nicht archiviert: weiter gesperrt.
        Assert.Equal(System.Net.HttpStatusCode.Conflict, (await Request(app.Admin(), rid, "Reopen 1.0")).StatusCode);
        // Wieder öffnen (Termin ändern öffnet die Fassung), dann geht der Löschantrag.
        (await app.Admin().PutAsJsonAsync($"/api/releases/{rid}/planned", new { planned = "2026-12-18" })).EnsureSuccessStatusCode();
        var cockpit = await app.Admin().GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/releases/{rid}/cockpit");
        Assert.True(cockpit.GetProperty("hasSeal").GetBoolean());
        // Nie allein: Der Antrag braucht eine zweite administrierende Person.
        app.As("admin2", "Administrator");
        (await Request(app.Admin(), rid, "Reopen 1.0")).EnsureSuccessStatusCode();
    }
}

/// <summary>Ohne zweite administrierende Person wird sofort gelöscht, mit Vermerk im Audit-Trail.</summary>
public sealed class ArchiveDeleteAloneTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Einzige_administrierende_Person_loescht_sofort()
    {
        var admin = app.Admin();
        var (rid, approver) = await Flow.SealedRelease(app, "Allein 1.0");
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        (await approver.PostAsync($"/api/releases/{rid}/archive", null)).EnsureSuccessStatusCode();
        var r = await (await admin.PostAsJsonAsync($"/api/releases/{rid}/delete-request", new { confirm = "Allein 1.0", reason = "Nur ein Test, bitte weg" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(r.GetProperty("deleted").GetBoolean());
        Assert.Equal(1, app.ScalarLong("SELECT COUNT(*) FROM audit WHERE action='Archiviertes Release gelöscht' AND detail LIKE '%ohne zweite Person%'"));
        Assert.ThrowsAny<Exception>(() => app.Sql("DELETE FROM seal_tombstones"));
        Assert.True((await admin.GetFromJsonAsync<JsonElement>("/api/audit/verify")).GetProperty("ok").GetBoolean());
    }
}
