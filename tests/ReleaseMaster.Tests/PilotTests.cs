using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ReleaseMaster.Api;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Autopilot im Cockpit: Vorschläge mit Begründung, Lernen, «Bis Go fehlt noch», Risiko aus der Geschichte,
/// Hypercare nach dem Go-Live und «Ihre Woche».</summary>
public sealed class PilotTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();
    private Db Db => _app.Services.GetRequiredService<Db>();

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        if (!r.IsSuccessStatusCode) throw new Exception($"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        var text = await r.Content.ReadAsStringAsync();
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private static Task<JsonElement> Pilot(HttpClient c, long rid) => c.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/cockpit").ContinueWith(t => t.Result.GetProperty("pilot"));

    private static string Inventory(string computer, string timestamp, (string Name, string Version)[] apps, string[] kbs) => JsonSerializer.Serialize(new
    {
        metadata = new { Timestamp = timestamp, Computername = computer, Release = "" },
        WindowsUpdates = kbs.Select(k => new { HotfixID = k, Description = "Security Update", InstalledOn = "" }),
        Applications = apps.Select(a => new { a.Name, a.Version }),
    });

    /// <summary>Release «Januar» mit zwei Inventar-Vorschlägen: Virenschutz 8.4.2 → 8.5.0 und KB5000002.</summary>
    private async Task<(HttpClient Admin, long Rid)> InventoryRelease()
    {
        var admin = _app.Admin();
        (await admin.PostAsJsonAsync("/api/apps", new { name = "Virenschutz", customer = "Musterbank AG", version = "8.4.2", status = "Aktiv" })).EnsureSuccessStatusCode();
        await Flow.Release(admin, "Vorher", "2026-12-17", "Musterbank AG");
        var rid = await Flow.Release(admin, "Januar", "2027-01-21", "Musterbank AG");
        var before = Inventory("SRV-A", "10-12-2026 10:00:00", [("Virenschutz", "8.4.2")], ["KB5000001"]);
        var after = Inventory("SRV-A", "08-01-2027 10:00:00", [("Virenschutz", "8.5.0")], ["KB5000001", "KB5000002"]);
        foreach (var (name, json) in new[] { ("a.json", before), ("b.json", after) })
            (await admin.PostAsync($"/api/apps/inventory/read?name={name}&customer=Musterbank%20AG", new StringContent(json))).EnsureSuccessStatusCode();
        return (admin, rid);
    }

    // ---------- 1 Vorschläge im Cockpit ----------

    [Fact]
    public async Task Cockpit_zeigt_Vorschlaege_mit_Begruendung_und_Uebernehmen_bestaetigt()
    {
        var (admin, rid) = await InventoryRelease();
        var inbox = (await Pilot(admin, rid)).GetProperty("inbox");
        var items = inbox.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.All(items, i => Assert.True(i.GetProperty("new").GetBoolean()));
        var ver = items.Single(i => i.GetProperty("key").GetString()!.StartsWith("ver:"));
        Assert.Contains("Inventar SRV-A", ver.GetProperty("why").GetString());
        Assert.Contains("Virenschutz", ver.GetProperty("never").GetString());

        // Leser sehen keine Vorschläge und dürfen nichts übernehmen.
        var reader = _app.As("leser", "Leser");
        Assert.Equal(JsonValueKind.Null, (await Pilot(reader, rid)).GetProperty("inbox").ValueKind);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync($"/api/releases/{rid}/pilot/take", new { keys = new[] { ver.GetProperty("key").GetString() } })).StatusCode);

        var taken = await Json(await admin.PostAsJsonAsync($"/api/releases/{rid}/pilot/take", new { keys = new[] { ver.GetProperty("key").GetString() } }));
        var eid = taken.GetProperty("created").EnumerateArray().Single().GetInt64();
        var entry = Db.Query("SELECT confirmed_by, origin FROM entries WHERE id=$a", r => (r.GetString(0), r.GetString(1)), eid).Single();
        Assert.Equal("admin", entry.Item1);
        Assert.StartsWith("Inventar", entry.Item2);

        // Übernommen heisst bestätigt: kein offener Punkt «nicht bestätigt», das Gate ist erfüllt.
        var cockpit = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/cockpit");
        Assert.True(cockpit.GetProperty("gates").EnumerateArray().First(g => g.GetProperty("id").GetString() == "confirmed").GetProperty("ok").GetBoolean());
        Assert.DoesNotContain(cockpit.GetProperty("pilot").GetProperty("goList").EnumerateArray(), i => i.GetProperty("id").GetString() == "bestaetigen");
        Assert.Single(cockpit.GetProperty("pilot").GetProperty("inbox").GetProperty("items").EnumerateArray());
        Assert.Contains("übernommen und bestätigt", await admin.GetStringAsync("/api/audit"));
    }

    [Fact]
    public async Task Nicht_dabei_blendet_aus_und_laesst_sich_zuruecknehmen()
    {
        var (admin, rid) = await InventoryRelease();
        (await admin.PostAsJsonAsync($"/api/releases/{rid}/pilot/skip", new { key = "kb:KB5000002" })).EnsureSuccessStatusCode();
        var inbox = (await Pilot(admin, rid)).GetProperty("inbox");
        Assert.Single(inbox.GetProperty("items").EnumerateArray());
        Assert.Equal("kb:KB5000002", inbox.GetProperty("skipped").EnumerateArray().Single().GetProperty("k").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync($"/api/releases/{rid}/pilot/skip", new { key = "chg:404" })).StatusCode);

        (await admin.PostAsJsonAsync($"/api/releases/{rid}/pilot/restore", new { key = "kb:KB5000002" })).EnsureSuccessStatusCode();
        Assert.Equal(2, (await Pilot(admin, rid)).GetProperty("inbox").GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Alle_uebernehmen_bestaetigt_nicht_und_Rueckgaengig_bringt_den_Vorschlag_zurueck()
    {
        var (admin, rid) = await InventoryRelease();
        var keys = (await Pilot(admin, rid)).GetProperty("inbox").GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()).ToArray();
        var ids = (await Json(await admin.PostAsJsonAsync($"/api/releases/{rid}/pilot/take", new { keys }))).GetProperty("created").EnumerateArray().Select(x => x.GetInt64()).ToList();
        Assert.Equal(2, ids.Count);
        // Bestätigt wird einzeln, nicht im Sammelklick.
        Assert.All(ids, id => Assert.Equal("", Db.Query("SELECT confirmed_at FROM entries WHERE id=$a", r => r.GetString(0), id).Single()));
        Assert.Empty((await Pilot(admin, rid)).GetProperty("inbox").GetProperty("items").EnumerateArray());

        // Rückgängig (Eintrag gelöscht): der Vorschlag ist wieder da.
        (await admin.DeleteAsync($"/api/entries/{ids[0]}")).EnsureSuccessStatusCode();
        Assert.Single((await Pilot(admin, rid)).GetProperty("inbox").GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Archiviertes_Release_und_Nie_mehr_ohne_Kunde()
    {
        var admin = _app.Admin();
        var rid = await Flow.Release(admin, "Ohne Kunde", "2027-01-21", "");
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync($"/api/releases/{rid}/pilot/skip", new { key = "kb:KB1", never = true })).StatusCode);
        Db.Write(tx => tx.Exec("UPDATE releases SET archived_at='2026-12-01T00:00:00Z' WHERE id=$a", rid));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/releases/{rid}/pilot/skip", new { key = "kb:KB1" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/releases/{rid}/pilot/take", new { keys = new[] { "kb:KB1" } })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/releases/{rid}/hypercare/dismiss", new { number = "1" })).StatusCode);
    }

    [Fact]
    public async Task Neu_gilt_nur_einen_Tag_lang()
    {
        var (admin, rid) = await InventoryRelease();
        Assert.True(PilotInboxes.ScanAll(Db, AppClock.UtcNow.AddDays(-2)) >= 2);
        Assert.Equal(0, PilotInboxes.ScanAll(Db, AppClock.UtcNow));
        var items = (await Pilot(admin, rid)).GetProperty("inbox").GetProperty("items").EnumerateArray().ToList();
        Assert.All(items, i => Assert.False(i.GetProperty("new").GetBoolean()));
    }

    // ---------- 7 Lernen ----------

    [Fact]
    public async Task Nie_mehr_fuer_den_Kunden_gilt_auch_fuer_das_naechste_Release_und_laesst_sich_vergessen()
    {
        var (admin, rid) = await InventoryRelease();
        // Ein zweites Release am gleichen Tag hat dasselbe Zeitfenster und damit dieselben Vorschläge.
        var other = await Flow.Release(admin, "Januar B", "2027-01-21", "Musterbank AG");
        Assert.Equal(2, (await Pilot(admin, other)).GetProperty("inbox").GetProperty("items").GetArrayLength());

        (await admin.PostAsJsonAsync($"/api/releases/{rid}/pilot/skip", new { key = "kb:KB5000002", never = true })).EnsureSuccessStatusCode();
        var inbox = (await Pilot(admin, other)).GetProperty("inbox");
        Assert.DoesNotContain(inbox.GetProperty("items").EnumerateArray(), i => i.GetProperty("key").GetString()!.StartsWith("kb:"));
        Assert.Contains(inbox.GetProperty("notes").EnumerateArray(), n => n.GetString()!.Contains("abgeschaltet"));
        Assert.Equal(1, inbox.GetProperty("learned").GetInt32());

        // Andere Kunden sind nicht betroffen.
        Assert.Empty(PilotLearn.Rules(Db, "Alpina Bank"));

        var learned = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/pilot/learned");
        var rule = learned.GetProperty("rules").EnumerateArray().Single();
        Assert.Contains("Windows-Updates", rule.GetProperty("text").GetString());

        // Vergessen geht nur für Regeln dieses Kunden, nie für andere Einstellungen.
        Db.Write(tx => tx.SetSetting("Mail:From", "a@b.ch"));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync($"/api/releases/{rid}/pilot/forget", new { key = "Mail:From" })).StatusCode);
        Assert.Equal("a@b.ch", Db.Query("SELECT value FROM settings WHERE key='Mail:From'", r => r.GetString(0)).Single());

        (await admin.PostAsJsonAsync($"/api/releases/{rid}/pilot/forget", new { key = rule.GetProperty("key").GetString() })).EnsureSuccessStatusCode();
        Assert.Equal(2, (await Pilot(admin, other)).GetProperty("inbox").GetProperty("items").GetArrayLength());
        Assert.Contains("Autopilot: Gelerntes vergessen", await admin.GetStringAsync("/api/audit"));
    }

    [Fact]
    public async Task Korrektur_an_einem_Vorschlag_lernt_der_Autopilot_pro_Kunde_und_Applikation()
    {
        var (admin, rid) = await InventoryRelease();
        var eid = (await Json(await admin.PostAsJsonAsync($"/api/releases/{rid}/pilot/take", new { keys = new[] { "ver:" + Db.Query("SELECT id FROM applications", r => r.GetInt64(0)).Single() + ":8.5.0" } })))
            .GetProperty("created").EnumerateArray().Single().GetInt64();
        var e = (await admin.GetFromJsonAsync<JsonElement[]>($"/api/releases/{rid}/entries"))!.Single(x => x.GetProperty("id").GetInt64() == eid);
        Assert.Equal("Neu", e.GetProperty("category").GetString());
        (await admin.PutAsJsonAsync($"/api/entries/{eid}", new
        {
            category = "Sicherheit", title = e.GetProperty("title").GetString(), description = e.GetProperty("description").GetString(), impact = "Virenschutz",
            reference = "", owner = "IT Security", impactLevel = "Gering", downtime = "Keine", testEvidence = "", rollback = "",
            rev = e.GetProperty("rev").GetInt64(),
        })).EnsureSuccessStatusCode();
        Assert.Contains("Autopilot hat gelernt", await admin.GetStringAsync("/api/audit"));

        var list = new List<AutoProposal> { new("ver:1:9.0", "inventory", "Inventar", "Virenschutz 8.5.0 → 9.0", "Inventar SRV-B",
            new EntryIn("Neu", "Virenschutz 8.5.0 → 9.0", "", "Virenschutz", ""), []) };
        var notes = new List<string>();
        PilotLearn.ApplyTo(Db, "musterbank ag", list, notes);
        Assert.Equal("Sicherheit", list[0].Entry.Category);
        Assert.Equal("IT Security", list[0].Entry.Owner);
        Assert.Equal("Gering", list[0].Entry.ImpactLevel);
        Assert.Contains("gelernt", list[0].Detail);
        Assert.DoesNotContain(Completeness.Owner, list[0].Open);

        // Testnachweis und Rollback lernt er nie; andere Kunden bleiben unberührt.
        Assert.Null(list[0].Entry.TestEvidence);
        var alpina = new List<AutoProposal> { list[0] with { Entry = new EntryIn("Neu", "x", "", "Virenschutz", "") } };
        PilotLearn.ApplyTo(Db, "Alpina Bank", alpina, notes);
        Assert.Equal("Neu", alpina[0].Entry.Category);

        // Spätere Änderungen (länger als einen Tag nach der Bestätigung) gelten nur für dieses Release.
        Db.Write(tx => tx.Exec("UPDATE entries SET confirmed_at='2026-01-01T00:00:00Z' WHERE id=$a", eid));
        var rev = Db.Query("SELECT rev FROM entries WHERE id=$a", r => r.GetInt64(0), eid).Single();
        (await admin.PutAsJsonAsync($"/api/entries/{eid}", new
        {
            category = "Fehlerbehebung", title = e.GetProperty("title").GetString(), description = e.GetProperty("description").GetString(), impact = "Virenschutz",
            reference = "", owner = "IT Security", impactLevel = "Gering", downtime = "Keine", testEvidence = "", rollback = "", rev,
        })).EnsureSuccessStatusCode();
        var later = new List<AutoProposal> { list[0] with { Entry = new EntryIn("Neu", "x", "", "Virenschutz", "") } };
        PilotLearn.ApplyTo(Db, "musterbank ag", later, notes);
        Assert.Equal("Sicherheit", later[0].Entry.Category);
    }

    // ---------- 2 Bis Go fehlt noch ----------

    [Fact]
    public async Task Bis_Go_fehlt_noch_loest_Luecken_mit_einem_Klick()
    {
        var admin = _app.Admin();
        var rid = await Flow.Release(admin, "Dezember", "2027-03-18", "Musterbank AG");
        HeatStore.Save(Db, [new HeatChange("71001", "Approved", "Firewall-Regel", new Dictionary<string, string> { ["Owner"] = "M. Keller", ["Test Plan"] = "Test in INT ok" })],
            "Export", "test", "1 Change");
        var eid = await Flow.Entry(admin, rid, new { category = "Neu", title = "Firewall-Regel", description = "x", impact = "Firewall", reference = "CHG 71001",
            rollback = "Getestet", impactLevel = "Gering", downtime = "Keine", textBusiness = "Nichts zu tun.", textTech = "Regel" });
        var complete = await Flow.Entry(admin, rid, Flow.Complete("TLS", "Niedrig"));

        var go = (await Pilot(admin, rid)).GetProperty("goList").EnumerateArray().ToList();
        var owner = go.Single(i => i.GetProperty("id").GetString() == "gap:" + Completeness.Owner);
        Assert.True(owner.GetProperty("blocking").GetBoolean());
        Assert.Contains("M. Keller", owner.GetProperty("how").GetString());
        var submit = go.Single(i => i.GetProperty("id").GetString() == "einreichen");

        // Lösungen ausführen wie die Oberfläche: die gewohnten Schnittstellen der Reihe nach.
        foreach (var item in new[] { owner, go.Single(i => i.GetProperty("id").GetString() == "gap:" + Completeness.Test), submit })
            foreach (var call in item.GetProperty("fix").GetProperty("calls").EnumerateArray())
            {
                var req = new HttpRequestMessage(new HttpMethod(call.GetProperty("method").GetString()!), call.GetProperty("url").GetString())
                    { Content = JsonContent.Create(call.GetProperty("body")) };
                (await admin.SendAsync(req)).EnsureSuccessStatusCode();
            }
        var row = Db.Query("SELECT owner, test_evidence FROM entries WHERE id=$a", r => (r.GetString(0), r.GetString(1)), eid).Single();
        Assert.Equal(("M. Keller", "Test in INT ok"), row);
        Assert.Equal("In Prüfung", Db.Query("SELECT status FROM entries WHERE id=$a", r => r.GetString(0), complete).Single());

        // Ein zweites «Übernehmen» ändert nichts mehr; unbekannte Felder werden abgelehnt.
        var again = await Json(await admin.PostAsJsonAsync($"/api/entries/{eid}/fill", new { field = "owner" }));
        Assert.False(again.GetProperty("filled").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/entries/{eid}/fill", new { field = "status" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.As("leser", "Leser").PostAsJsonAsync($"/api/entries/{eid}/fill", new { field = "owner" })).StatusCode);

        go = (await Pilot(admin, rid)).GetProperty("goList").EnumerateArray().ToList();
        Assert.DoesNotContain(go, i => i.GetProperty("id").GetString()!.StartsWith("gap:Verantwortliche"));
        Assert.Contains(go, i => i.GetProperty("id").GetString() == "pruefen");
    }

    [Fact]
    public async Task Bis_Go_fehlt_noch_schlaegt_bei_Freeze_den_naechsten_freien_Tag_vor()
    {
        var admin = _app.Admin();
        (await admin.PostAsJsonAsync("/api/freezes", new { start = "2027-03-15", end = "2027-03-19", name = "Quartal" })).EnsureSuccessStatusCode();
        var rid = await Flow.Release(admin, "Quartal", "2027-03-17", "Musterbank AG");
        await Flow.Entry(admin, rid);
        var freeze = (await Pilot(admin, rid)).GetProperty("goList").EnumerateArray().Single(i => i.GetProperty("id").GetString() == "freeze");
        var call = freeze.GetProperty("fix").GetProperty("calls").EnumerateArray().Single();
        Assert.Equal("PUT", call.GetProperty("method").GetString());
        var day = call.GetProperty("body").GetProperty("planned").GetString()!;
        Assert.True(string.CompareOrdinal(day, "2027-03-19") > 0);
        (await admin.PutAsJsonAsync(call.GetProperty("url").GetString(), new { planned = day })).EnsureSuccessStatusCode();
        Assert.DoesNotContain((await Pilot(admin, rid)).GetProperty("goList").EnumerateArray(), i => i.GetProperty("id").GetString() == "freeze");
    }

    // ---------- 3 Risiko aus der Geschichte ----------

    [Fact]
    public async Task Fruehere_Rollbacks_derselben_Applikation_warnen_und_setzen_Speziell_testen()
    {
        var admin = _app.Admin();
        var old = await Flow.Release(admin, "Oktober", "2026-10-15", "Musterbank AG");
        await Flow.Entry(admin, old, new { category = "Neu", title = "Zahlungsverkehr 6.2", description = "Update", impact = "Zahlungsverkehr", reference = "CHG 1" });
        _app.Sql($"UPDATE releases SET live_state='Zurückgerollt', rollback_reason='SIC-Schnittstelle fiel aus', status='Freigegeben' WHERE id={old}");
        // Anderer Kunde: zählt nicht als «letzte Updates», aber als Hinweis.
        var rid = await Flow.Release(admin, "Januar", "2027-01-21", "Musterbank AG");
        var eid = await Flow.Entry(admin, rid, new { category = "Neu", title = "Zahlungsverkehr 6.4", description = "Update", impact = "Zahlungsverkehr", reference = "CHG 2" });

        var warn = (await Pilot(admin, rid)).GetProperty("warnings").EnumerateArray().Single(w => w.GetProperty("id").GetString()!.StartsWith("app:"));
        Assert.Equal("hoch", warn.GetProperty("level").GetString());
        Assert.Contains("Zahlungsverkehr", warn.GetProperty("title").GetString());
        Assert.Contains("zurückgerollt: SIC-Schnittstelle", warn.GetProperty("why").GetString());
        var call = warn.GetProperty("fix").GetProperty("calls").EnumerateArray().Single();
        (await admin.PostAsJsonAsync(call.GetProperty("url").GetString(), call.GetProperty("body"))).EnsureSuccessStatusCode();
        var row = Db.Query("SELECT special_test, test_hint FROM entries WHERE id=$a", r => (r.GetInt64(0), r.GetString(1)), eid).Single();
        Assert.Equal(1, row.Item1);
        Assert.Contains("früherer Probleme", row.Item2);
        // Ist der Eintrag markiert, bietet die Warnung keine Lösung mehr an.
        var again = (await Pilot(admin, rid)).GetProperty("warnings").EnumerateArray().Single(w => w.GetProperty("id").GetString()!.StartsWith("app:"));
        Assert.Equal(JsonValueKind.Null, again.GetProperty("fix").ValueKind);

        // Leser sehen die Warnung, aber ohne Knopf.
        var reader = (await Pilot(_app.As("leser", "Leser"), rid)).GetProperty("warnings").EnumerateArray().Single(w => w.GetProperty("id").GetString()!.StartsWith("app:"));
        Assert.Equal(JsonValueKind.Null, reader.GetProperty("fix").ValueKind);
    }

    [Fact]
    public async Task Speziell_testen_hebt_eine_Freigabe_auf()
    {
        var (rid, approver) = await Flow.ReadyRelease(_app, "Bereit", "2027-02-18");
        var admin = _app.Admin();
        var eid = Db.Query("SELECT id FROM entries WHERE release_id=$a", r => r.GetInt64(0), rid).Single();
        (await admin.PostAsJsonAsync($"/api/entries/{eid}/special-test", new { hint = "Bitte SIC testen" })).EnsureSuccessStatusCode();
        Assert.Equal("In Prüfung", Db.Query("SELECT status FROM entries WHERE id=$a", r => r.GetString(0), eid).Single());
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.As("leser", "Leser").PostAsJsonAsync($"/api/entries/{eid}/special-test", new { hint = "x" })).StatusCode);
    }

    // ---------- 8 Hypercare ----------

    [Fact]
    public async Task Hypercare_haengt_Incidents_zur_gleichen_Applikation_an_und_schlaegt_Rollback_vor()
    {
        var admin = _app.Admin();
        var rid = await Flow.Release(admin, "Live", "2026-12-10", "Musterbank AG");
        await Flow.Entry(admin, rid, new { category = "Neu", title = "E-Banking 5.1", description = "Update", impact = "E-Banking Portal", reference = "CHG 3" });
        var ended = AppClock.UtcNow.AddHours(-3);
        _app.Sql($"UPDATE releases SET status='Freigegeben', live_state='Abgeschlossen', live_started_at='{ended.AddHours(-2):o}', live_ended_at='{ended:o}' WHERE id={rid}");
        // Heat liefert Zeiten ohne Zone in der Ortszeit der App (nicht des Servers).
        string At(DateTime t) => AppClock.ToLocal(t).ToString("dd.MM.yyyy HH:mm");
        HeatStore.SaveIncidents(Db, [
            new HeatChange("90001", "Active", "E-Banking Portal: Login langsam", new Dictionary<string, string> { ["Created On"] = At(ended.AddHours(1)), ["Company"] = "Musterbank AG" }),
            new HeatChange("90002", "Active", "Fehler im E-Banking Portal", new Dictionary<string, string> { ["Created On"] = At(ended.AddHours(2)), ["Company"] = "Musterbank AG" }),
            new HeatChange("90003", "Active", "E-Banking Portal down", new Dictionary<string, string> { ["Created On"] = At(ended.AddHours(1)), ["Company"] = "Alpina Bank" }),
            new HeatChange("90004", "Active", "E-Banking Portal alt", new Dictionary<string, string> { ["Created On"] = At(ended.AddDays(-5)), ["Company"] = "Musterbank AG" }),
            new HeatChange("90005", "Active", "Drucker", new Dictionary<string, string> { ["Created On"] = At(ended.AddHours(1)), ["Company"] = "Musterbank AG" }),
        ]);
        var hc = (await Pilot(admin, rid)).GetProperty("hypercare");
        Assert.True(hc.GetProperty("active").GetBoolean());
        Assert.Equal(["90001", "90002"], hc.GetProperty("incidents").EnumerateArray().Select(i => i.GetProperty("number").GetString()).ToArray());
        Assert.True(hc.GetProperty("suggestRollback").GetBoolean());

        var tips = await admin.GetFromJsonAsync<JsonElement>("/api/tips");
        Assert.Contains(tips.GetProperty("tips").EnumerateArray(), t => t.GetProperty("kind").GetString() == "hypercare" && t.GetProperty("important").GetBoolean());

        (await admin.PostAsJsonAsync($"/api/releases/{rid}/hypercare/dismiss", new { number = "90002" })).EnsureSuccessStatusCode();
        hc = (await Pilot(admin, rid)).GetProperty("hypercare");
        Assert.Single(hc.GetProperty("incidents").EnumerateArray());
        Assert.False(hc.GetProperty("suggestRollback").GetBoolean());

        // Beim nächsten Release derselben Applikation warnt die Geschichte.
        var next = await Flow.Release(admin, "Februar", "2027-02-18", "Musterbank AG");
        await Flow.Entry(admin, next, new { category = "Neu", title = "E-Banking 5.2", description = "Update", impact = "E-Banking Portal", reference = "CHG 4" });
        var warn = (await Pilot(admin, next)).GetProperty("warnings").EnumerateArray().Single(w => w.GetProperty("id").GetString()!.StartsWith("app:"));
        Assert.Contains("Incident 90001", warn.GetProperty("why").GetString());
    }

    // ---------- 6 Ihre Woche ----------

    [Fact]
    public async Task Ihre_Woche_nennt_blockierte_und_bereite_Releases()
    {
        var admin = _app.Admin();
        var today = AppClock.Today;
        var blocked = await Flow.Release(admin, "Blockiert", today.AddDays(2).ToString("yyyy-MM-dd"), "Musterbank AG");
        await Flow.Entry(admin, blocked, new { category = "Neu", title = "Ohne Angaben", description = "x", impact = "", reference = "" });
        (await admin.PostAsJsonAsync("/api/freezes", new { start = today.AddDays(3).ToString("yyyy-MM-dd"), end = today.AddDays(5).ToString("yyyy-MM-dd"), name = "Abschluss" })).EnsureSuccessStatusCode();
        var b = await admin.GetFromJsonAsync<JsonElement>("/api/me/briefing");
        var items = b.GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(items, i => i.GetProperty("title").GetString()!.Contains("«Blockiert»") && i.GetProperty("level").GetString() == "rot");
        Assert.Contains(items, i => i.GetProperty("title").GetString()!.Contains("Freeze «Abschluss»"));
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.As("leser", "Leser").GetAsync("/api/me/briefing")).StatusCode);
    }

    [Fact]
    public async Task Neues_Release_oeffnet_direkt_im_Cockpit()
    {
        var js = await Frontend.AppJs(_app.CreateClient());
        Assert.Contains("'#/release/') + r.id", js);
        Assert.Contains("function todoCard", js);
    }
}
