using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Api;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

public sealed class GateTests
{
    private static readonly ReleaseRow R = new(1, "Kernbank", "Musterbank AG", "v0.1", "Entwurf", "2026-12-19");

    private static Entry E(string status = "Freigegeben", string impact = "Gering", string downtime = "Keine", string rollback = "Getestet",
        string textBusiness = "Fach", string textMgmt = "Mgmt", string testEvidence = "Protokoll", string category = "Neu") =>
        new(1, 1, status, category, "Titel", "Beschreibung", textBusiness, "Tech", "E-Banking", "CHG-1", "S. Brunner", testEvidence,
            rollback, impact, downtime, 1, "", "", textMgmt);

    private static Gate G(Gate[] gates, string id) => gates.Single(g => g.Id == id);

    [Fact]
    public void Alles_erfuellt_ergibt_100_Prozent()
    {
        var g = Gates.Evaluate(R, [E()], []);
        Assert.All(g.Where(x => x.Active), x => Assert.True(x.Ok, x.Id));
        Assert.Equal(100, Gates.Readiness(g));
        Assert.False(G(g, "heat").Active);
    }

    [Fact]
    public void Gates_offen_bei_neuem_Eintrag()
    {
        var g = Gates.Evaluate(R, [E(status: "Entwurf", testEvidence: "", textBusiness: "")], []);
        Assert.False(G(g, "complete").Ok);
        Assert.False(G(g, "approved").Ok);
        Assert.False(G(g, "texts").Ok);
        Assert.True(Gates.Readiness(g) < 100);
    }

    [Fact]
    public void Release_ohne_Eintraege_ist_nicht_bereit() =>
        Assert.False(G(Gates.Evaluate(R, [], []), "complete").Ok);

    [Fact]
    public void Hoch_ohne_getesteten_Rollback_verletzt_G2()
    {
        var g = Gates.Evaluate(R, [E(impact: "Hoch", downtime: "Über 30 Minuten", rollback: "Beschrieben, nicht getestet")], []);
        Assert.False(G(g, "rollback").Ok);
        Assert.True(G(Gates.Evaluate(R, [E(impact: "Hoch", downtime: "Über 30 Minuten")], []), "rollback").Ok);
    }

    [Fact]
    public void Einfuehrung_im_Freeze_verletzt_G4()
    {
        var g = Gates.Evaluate(R, [E()], [("2026-12-18", "2027-01-04", "Jahresende")]);
        Assert.False(G(g, "freeze").Ok);
        Assert.Contains("Jahresende", G(g, "freeze").Detail);
    }

    [Fact]
    public void Fehlendes_Datum_meldet_Einfuehrungsdatum_fehlt()
    {
        var g = Gates.Evaluate(R with { Planned = "" }, [E()], []);
        Assert.False(G(g, "freeze").Ok);
        Assert.Contains("Einführungsdatum fehlt", G(g, "freeze").Detail);
    }

    [Fact]
    public void Management_Text_noetig_fuer_Risiko_Mittel()
    {
        var mittel = E(impact: "Mittel", downtime: "Unter 30 Minuten", textMgmt: "");
        Assert.Equal("Mittel", mittel.Risk);
        Assert.False(G(Gates.Evaluate(R, [mittel], []), "texts").Ok);
        Assert.True(G(Gates.Evaluate(R, [E(textMgmt: "")], []), "texts").Ok); // Niedrig: keine Management-Fassung
    }

    [Theory]
    [InlineData(0, false, false, false, "Sammeln")]
    [InlineData(2, true, false, false, "Prüfen")]
    [InlineData(2, true, true, false, "Go-Live")]
    [InlineData(2, true, true, true, "Nachbetrachtung")]
    [InlineData(2, true, true, true, "Archiviert")]
    public void Lebenszyklus(int entries, bool allInReview, bool sealedCurrent, bool liveDone, string expected)
    {
        var archived = expected == "Archiviert";
        Assert.Equal(expected, Lifecycle.Stage(entries, allInReview, false, sealedCurrent, liveDone, archived));
    }

    [Fact]
    public void Lebenszyklus_Go_No_Go_wenn_alles_freigegeben() =>
        Assert.Equal("Go/No-Go", Lifecycle.Stage(2, true, true, false, false, false));
}

public sealed class CockpitTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Cockpit_liefert_Bereitschaft_und_Stufe()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Cockpit 1");
        await Flow.Entry(admin, rid);
        var c = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/cockpit");
        Assert.Equal("Sammeln", c.GetProperty("stage").GetString());
        Assert.InRange(c.GetProperty("readiness").GetInt32(), 1, 99);
        Assert.Equal(6, c.GetProperty("gates").GetArrayLength());
        Assert.True(c.GetProperty("todos").GetArrayLength() > 0);
    }

    [Fact]
    public async Task Management_Text_wird_gespeichert()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Mgmt");
        var eid = await Flow.Entry(admin, rid);
        var e = await admin.GetFromJsonAsync<JsonElement>($"/api/entries/{eid}");
        Assert.Equal("Sicherheit auf aktuellem Stand.", e.GetProperty("textMgmt").GetString());
    }

    [Fact]
    public async Task Go_mit_offenem_Gate_gibt_409_mit_Gate_Namen()
    {
        var (rid, approver) = await Flow.ReadyRelease(app, "Freeze-Go", "2026-12-24");
        app.Sql("INSERT INTO freeze_windows(name, start_date, end_date) VALUES('Jahresende Test', '2026-12-21', '2027-01-04')");
        var r = await approver.PostAsync($"/api/releases/{rid}/approve", null);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Contains("Freeze", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Go_mit_allen_Gates_versiegelt()
    {
        var (rid, approver) = await Flow.ReadyRelease(app, "Go ok", AppClock.Now.AddDays(3).ToString("yyyy-MM-dd"));
        var r = await approver.PostAsync($"/api/releases/{rid}/approve", null);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var c = await approver.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/cockpit");
        Assert.Equal("Go-Live", c.GetProperty("stage").GetString());
    }

    [Fact]
    public async Task NoGo_braucht_Begruendung_und_steht_im_Audit()
    {
        var (rid, approver) = await Flow.ReadyRelease(app, "NoGo", AppClock.Now.AddDays(3).ToString("yyyy-MM-dd"));
        Assert.Equal(HttpStatusCode.BadRequest, (await approver.PostAsJsonAsync($"/api/releases/{rid}/nogo", new { reason = " " })).StatusCode);
        (await approver.PostAsJsonAsync($"/api/releases/{rid}/nogo", new { reason = "Testprotokoll unvollständig" })).EnsureSuccessStatusCode();
        var c = await approver.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/cockpit");
        Assert.Equal("Testprotokoll unvollständig", c.GetProperty("nogo").GetString());
        var audit = await app.Admin().GetStringAsync("/api/audit");
        Assert.Contains("No-Go", audit);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.As("leserin", "Leser").PostAsJsonAsync($"/api/releases/{rid}/nogo", new { reason = "x" })).StatusCode);
    }

    [Fact]
    public async Task Aenderungen_landen_in_der_Historie()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Historie");
        var eid = await Flow.Entry(admin, rid);
        Assert.Equal(1, app.ScalarLong($"SELECT COUNT(*) FROM entry_history WHERE entry_id={eid}"));
        (await admin.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" })).EnsureSuccessStatusCode();
        Assert.Equal(2, app.ScalarLong($"SELECT COUNT(*) FROM entry_history WHERE entry_id={eid}"));
    }
}

public sealed class MigrationTests
{
    [Fact]
    public void Migration_von_Schema_2_behaelt_Daten()
    {
        var path = Path.Combine(Path.GetTempPath(), "rm-mig-" + Guid.NewGuid().ToString("N") + ".db");
        var db = new Db(path);
        db.Init();
        db.Write(tx =>
        {
            tx.Exec("INSERT INTO releases(name, customer, version, status, planned) VALUES('Alt','Kunde','v0.1','Entwurf','')");
            tx.Exec("INSERT INTO entries(release_id, category, title, description, impact, reference) VALUES(1,'Neu','Bleibt','','','')");
            // Stand von Schema 2 herstellen: alles von Schema 3 entfernen.
            tx.Exec("""
                ALTER TABLE entries DROP COLUMN text_mgmt; ALTER TABLE releases DROP COLUMN nogo_reason; ALTER TABLE releases DROP COLUMN archived_at;
                DROP TABLE freeze_windows; DROP TABLE calendar_events; DROP TABLE recipients; DROP TABLE auditor_links; DROP TABLE entry_history; DROP TABLE release_apps; DROP TABLE applications; DROP TABLE import_templates; DROP TABLE list_rows; DROP TABLE lists;
                ALTER TABLE users DROP COLUMN session_stamp; ALTER TABLE users DROP COLUMN pending_change; ALTER TABLE users DROP COLUMN pending_change_by; ALTER TABLE users DROP COLUMN pending_hash;
                DROP TABLE golive_steps; ALTER TABLE releases DROP COLUMN live_state; ALTER TABLE releases DROP COLUMN live_started_at; ALTER TABLE releases DROP COLUMN live_ended_at; ALTER TABLE releases DROP COLUMN rollback_reason; ALTER TABLE releases DROP COLUMN hypercare_until; ALTER TABLE releases DROP COLUMN hypercare_contact;
                DROP TABLE announcements; ALTER TABLE releases DROP COLUMN review_result; ALTER TABLE releases DROP COLUMN review_issues; ALTER TABLE releases DROP COLUMN review_lesson; ALTER TABLE releases DROP COLUMN review_by; ALTER TABLE releases DROP COLUMN review_at; ALTER TABLE releases DROP COLUMN window_from; ALTER TABLE releases DROP COLUMN window_to; ALTER TABLE releases DROP COLUMN announce;
                PRAGMA user_version = 2;
                """);
            return 0;
        });
        db.Init();
        Assert.Equal("Bleibt", db.Query("SELECT title FROM entries", r => r.GetString(0)).Single());
        Assert.Equal((long)Db.SchemaVersion, db.Query("PRAGMA user_version", r => r.GetInt64(0)).Single());
        Assert.Equal("", db.Query("SELECT text_mgmt FROM entries", r => r.GetString(0)).Single());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(path);
    }
}
