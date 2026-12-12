using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Kundenkartei, Release-Rhythmus, Autopilot, «Nur bestätigen» und Soll/Ist nach dem Go-Live (Schema 12).</summary>
public sealed class AutopilotTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();
    private Db Db => _app.Services.GetRequiredService<Db>();

    // 4×4 Pixel, RGB ohne Transparenz.
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAQAAAAECAIAAAAmkwkpAAAAEElEQVR4nGOQ9bsBRwzEcQABghQxcs6DfwAAAABJRU5ErkJggg==";

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        if (!r.IsSuccessStatusCode) throw new Exception($"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<long> App(HttpClient c, string name, string customer, string version = "", string owner = "")
    {
        var id = await Flow.Id(await c.PostAsJsonAsync("/api/apps", new { name, customer, version, owner, status = "Aktiv" }));
        return id;
    }

    private static string Inventory(string computer, string timestamp, (string Name, string Version)[] apps, string[] kbs) => JsonSerializer.Serialize(new
    {
        metadata = new { Timestamp = timestamp, Computername = computer, Release = "" },
        WindowsUpdates = kbs.Select(k => new { HotfixID = k, Description = "Security Update", InstalledOn = "" }),
        Applications = apps.Select(a => new { a.Name, a.Version }),
    });

    // ---------- Regeln ohne Datenbank ----------

    [Fact]
    public void Rhythmus_findet_den_richtigen_Tag()
    {
        Assert.Equal(new DateOnly(2027, 1, 21), Customers.DayInMonth(2027, 1, 3, 4));   // 3. Donnerstag
        Assert.Equal(new DateOnly(2027, 1, 29), Customers.DayInMonth(2027, 1, 5, 5));   // letzter Freitag
        Assert.Equal(new DateOnly(2027, 1, 4), Customers.DayInMonth(2027, 1, 1, 1));    // 1. Montag
        var c = new Customer(1, "K", "", "", "", false, 3, 4, 21, "", "", "");
        Assert.Equal(new DateOnly(2027, 1, 21), Customers.NextDate(c, new DateOnly(2027, 1, 21)));
        Assert.Equal(new DateOnly(2027, 2, 18), Customers.NextDate(c, new DateOnly(2027, 1, 22)));
        Assert.Null(Customers.NextDate(c with { RhythmNth = 0, RhythmWeekday = 0 }, new DateOnly(2027, 1, 1)));
        Assert.Contains("3. Donnerstag", Customers.RhythmText(c));
    }

    [Fact]
    public void Logo_nur_ohne_Transparenz()
    {
        var b = Convert.FromBase64String(Png);
        Assert.Null(Customers.ParseLogo("data:image/png;base64," + Png).Error);
        b[25] = 6; // RGBA
        Assert.Contains("transparent", Customers.ParseLogo("data:image/png;base64," + Convert.ToBase64String(b)).Error);
        Assert.Null(Customers.ParseLogo("data:image/jpeg;base64," + Convert.ToBase64String([0xFF, 0xD8, 0xFF, 0xE0, 0, 0])).Error);
        Assert.NotNull(Customers.ParseLogo("data:image/gif;base64,R0lGODlh").Error);
        Assert.NotNull(Customers.ParseLogo("data:image/png;base64," + Convert.ToBase64String(new byte[Customers.MaxLogoBytes + 10])).Error);
    }

    [Theory]
    [InlineData("26-11-2026 14:38:53", 2026, 11, 26)]
    [InlineData("14.01.2027 08:00", 2027, 1, 14)]
    [InlineData("2027-01-14T08:00:00Z", 2027, 1, 14)]
    [InlineData("1/14/2027 8:00 AM", 2027, 1, 14)]
    [InlineData("2027-01-14", 2027, 1, 14)]
    public void Datum_aus_Heat_und_Inventar(string v, int y, int m, int d) => Assert.Equal(new DateOnly(y, m, d), Autopilot.ParseDate(v));

    [Fact]
    public void Zielversion_aus_dem_Text()
    {
        Assert.Equal("8.5.0", Verify.TargetVersion("Virenschutz 8.4.2 → 8.5.0"));
        Assert.Equal("6.3.1", Verify.TargetVersion("Update auf Version 6.3.1 im Wartungsfenster"));
        Assert.Equal("", Verify.TargetVersion("Zertifikat erneuern"));
    }

    // ---------- Kundenkartei ----------

    [Fact, Trait("Db", "SqliteOnly")] // stellt einen alten SQLite-Stand her (PRAGMA user_version)
    public async Task Kundenkartei_uebernimmt_alte_Kunden_und_benennt_ueberall_um()
    {
        var admin = _app.Admin();
        var rid = await Flow.Release(admin, "Alt 1", customer: "Musterbank AG");
        await App(admin, "E-Banking", "Musterbank AG");
        // Stand vor Schema 12: Kundennamen nur als Text.
        _app.Sql("DELETE FROM customers; PRAGMA user_version = 11;");
        var db = _app.OpenDb();
        db.Init();
        Assert.Equal(["Musterbank AG"], db.Query("SELECT name FROM customers", r => r.GetString(0)));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        var list = await admin.GetFromJsonAsync<JsonElement[]>("/api/customers");
        var c = Assert.Single(list!);
        Assert.Equal(1, c.GetProperty("releases").GetInt32());
        var id = c.GetProperty("id").GetInt64();

        (await admin.PutAsJsonAsync($"/api/customers/{id}/name", new { name = "Musterbank Schweiz AG" })).EnsureSuccessStatusCode();
        var r = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}");
        Assert.Equal("Musterbank Schweiz AG", r.GetProperty("release").GetProperty("customer").GetString());
        var apps = await admin.GetFromJsonAsync<JsonElement[]>("/api/apps");
        Assert.All(apps!, a => Assert.Equal("Musterbank Schweiz AG", a.GetProperty("customer").GetString()));
        Assert.Contains("Kunde umbenannt", await admin.GetStringAsync("/api/audit"));
        // Autoren dürfen nicht umbenennen.
        var author = _app.As("autor", "Autor");
        Assert.Equal(HttpStatusCode.Forbidden, (await author.PutAsJsonAsync($"/api/customers/{id}/name", new { name = "X" })).StatusCode);
    }

    [Fact]
    public async Task Neues_Release_bekommt_Kontakte_und_Vorankuendigung_aus_der_Kartei()
    {
        var admin = _app.Admin();
        var id = await Flow.Id(await admin.PostAsJsonAsync("/api/customers", new { name = "Alpina Bank" }));
        (await admin.PutAsJsonAsync($"/api/customers/{id}", new { shortName = "Alpina", announce = new[] { 7 } })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync($"/api/customers/{id}/contacts", new { name = "F. Meier", email = "f.meier@alpina.example", audience = "fach" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/customers/{id}/contacts", new { name = "F. Meier", email = "F.Meier@alpina.example", audience = "fach" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/customers/{id}/contacts", new { name = "X", email = "kein-mail", audience = "fach" })).StatusCode);

        var rid = await Flow.Release(admin, "Alpina 1", "2027-02-10", "Alpina Bank");
        var rec = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/recipients");
        Assert.Contains("f.meier@alpina.example", rec.ToString());
        Assert.Equal("7", Db.Query("SELECT announce FROM releases WHERE id=$a", r => r.GetString(0), rid).Single());
        // Doppelt übernehmen fügt nichts hinzu.
        var again = await Json(await admin.PostAsync($"/api/releases/{rid}/recipients/from-customer", null));
        Assert.Equal(0, again.GetProperty("added").GetInt32());
    }

    [Fact]
    public async Task Freeze_Fenster_kann_nur_fuer_einen_Kunden_gelten()
    {
        var admin = _app.Admin();
        (await admin.PostAsJsonAsync("/api/freezes", new { name = "Jahresabschluss Alpina", start = "2027-01-18", end = "2027-01-25", customer = "Alpina Bank" })).EnsureSuccessStatusCode();
        var muster = await Flow.Release(admin, "Muster Jan", "2027-01-21", "Musterbank AG");
        var alpina = await Flow.Release(admin, "Alpina Jan", "2027-01-21", "Alpina Bank");
        bool FreezeOk(JsonElement c) => c.GetProperty("gates").EnumerateArray().First(g => g.GetProperty("id").GetString() == "freeze").GetProperty("ok").GetBoolean();
        Assert.True(FreezeOk(await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{muster}/cockpit")));
        Assert.False(FreezeOk(await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{alpina}/cockpit")));
    }

    [Fact]
    public async Task Logo_erscheint_im_PDF()
    {
        var admin = _app.Admin();
        var rid = await Flow.Release(admin, "Logo 1", customer: "Musterbank AG");
        await Flow.Entry(admin, rid);
        var without = await admin.GetByteArrayAsync($"/api/releases/{rid}/pdf");
        var id = (await admin.GetFromJsonAsync<JsonElement[]>("/api/customers"))!.Single().GetProperty("id").GetInt64();
        (await admin.PutAsJsonAsync($"/api/customers/{id}/logo", new { logo = "data:image/png;base64," + Png })).EnsureSuccessStatusCode();
        var with = await admin.GetByteArrayAsync($"/api/releases/{rid}/pdf");
        Assert.True(with.Length > without.Length);
        Assert.Contains("/Image", Encoding.Latin1.GetString(with));
        Assert.DoesNotContain("/Interpolate true", Encoding.Latin1.GetString(with));
    }

    // ---------- Autopilot und Bestätigen ----------

    [Fact]
    public async Task Autopilot_stellt_Entwurf_zusammen_und_Go_wartet_auf_Bestaetigung()
    {
        var admin = _app.Admin();
        await Flow.Release(admin, "Vorheriges", "2026-12-17", "Musterbank AG");
        var av = await App(admin, "Virenschutz", "Musterbank AG", "8.4.2", "IT Security");
        (await admin.PutAsJsonAsync($"/api/apps/{av}/recurring", new { recurring = true })).EnsureSuccessStatusCode();
        var rid = await Flow.Release(admin, "Patchday Januar", "2027-01-21", "Musterbank AG");

        Dictionary<string, string> X(string date, string company) => new() { ["Scheduled Start Date"] = date, ["Company"] = company };
        HeatStore.Save(Db, [
            new HeatChange("70001", "Approved", "_ Zertifikat Login-Server erneuern", new Dictionary<string, string>(X("14.01.2027 08:00", "Musterbank AG"))
                { ["Owner"] = "M. Keller", ["Test Plan"] = "Test in INT erfolgreich", ["Backout Plan"] = "Getestet: altes Zertifikat binden", ["Description"] = "Zertifikat läuft ab." }),
            new HeatChange("70002", "Requested", "Noch nicht genehmigt", X("15.01.2027", "Musterbank AG")),
            new HeatChange("70003", "Approved", "Anderer Kunde", X("15.01.2027", "Alpina Bank")),
            new HeatChange("70004", "Approved", "Ohne Datum", new Dictionary<string, string> { ["Company"] = "Musterbank AG" }),
            new HeatChange("70005", "Approved", "Zu früh", X("01.12.2026", "Musterbank AG")),
        ], "Export", "test", "5 Changes");

        var plan = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/autopilot");
        Assert.Equal("2026-12-18", plan.GetProperty("from").GetString());
        var keys = plan.GetProperty("proposals").EnumerateArray().Select(p => p.GetProperty("key").GetString()).ToList();
        Assert.Contains("chg:70001", keys);
        Assert.Contains("app:" + av, keys);
        Assert.DoesNotContain("chg:70002", keys);
        Assert.DoesNotContain("chg:70003", keys);
        Assert.DoesNotContain("chg:70004", keys);
        Assert.DoesNotContain("chg:70005", keys);
        var notes = plan.GetProperty("notes").ToString();
        Assert.Contains("nicht vom CAB genehmigt", notes);
        Assert.Contains("ohne geplantes Datum", notes);
        var chg = plan.GetProperty("proposals").EnumerateArray().First(p => p.GetProperty("key").GetString() == "chg:70001");
        Assert.True(chg.GetProperty("complete").GetBoolean());

        // Leser dürfen nicht übernehmen.
        var reader = _app.As("leser", "Leser");
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync($"/api/releases/{rid}/autopilot", new { keys = (string[]?)null })).StatusCode);

        var applied = await Json(await admin.PostAsJsonAsync($"/api/releases/{rid}/autopilot", new { keys = (string[]?)null }));
        Assert.Equal(2, applied.GetProperty("created").GetArrayLength());

        var cockpit = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/cockpit");
        var gate = cockpit.GetProperty("gates").EnumerateArray().First(g => g.GetProperty("id").GetString() == "confirmed");
        Assert.True(gate.GetProperty("active").GetBoolean());
        Assert.False(gate.GetProperty("ok").GetBoolean());

        // Bereits verwendete Changes schlägt der Autopilot nicht noch einmal vor.
        var plan2 = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/autopilot");
        Assert.Equal(0, plan2.GetProperty("proposals").GetArrayLength());

        var stack = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/confirm");
        Assert.Equal(2, stack.GetProperty("cards").GetArrayLength());
        foreach (var card in stack.GetProperty("cards").EnumerateArray())
        {
            var accept = card.GetProperty("proposals").EnumerateArray().Select(p => p.GetProperty("field").GetString()).ToArray();
            (await admin.PostAsJsonAsync($"/api/entries/{card.GetProperty("id").GetInt64()}/confirm", new { rev = card.GetProperty("rev").GetInt64(), accept })).EnsureSuccessStatusCode();
        }
        stack = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/confirm");
        Assert.Equal(0, stack.GetProperty("cards").GetArrayLength());
        Assert.Equal(2, stack.GetProperty("confirmed").GetInt32());
        cockpit = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/cockpit");
        Assert.True(cockpit.GetProperty("gates").EnumerateArray().First(g => g.GetProperty("id").GetString() == "confirmed").GetProperty("ok").GetBoolean());

        var entries = await admin.GetFromJsonAsync<JsonElement[]>($"/api/releases/{rid}/entries");
        var cert = entries!.First(e => e.GetProperty("reference").GetString() == "CHG 70001");
        Assert.Equal("M. Keller", cert.GetProperty("owner").GetString());
        Assert.Equal("Getestet", cert.GetProperty("rollback").GetString());
        Assert.StartsWith("Ticket · Change 70001", cert.GetProperty("origin").GetString());
        var virus = entries!.First(e => e.GetProperty("origin").GetString()!.StartsWith("Immer dabei"));
        Assert.Equal("", virus.GetProperty("testEvidence").GetString()); // nie aus früheren Daten oder Annahmen

        var audit = await admin.GetStringAsync("/api/audit");
        Assert.Contains("Autopilot: Entwurf zusammengestellt", audit);
        Assert.Contains("Vorschlag des Autopiloten bestätigt", audit);
    }

    [Fact]
    public async Task Bestaetigen_mit_alter_Revision_scheitert_und_Speichern_bestaetigt()
    {
        var admin = _app.Admin();
        var av = await App(admin, "Druckdienst", "Musterbank AG", "3.2");
        (await admin.PutAsJsonAsync($"/api/apps/{av}/recurring", new { recurring = true })).EnsureSuccessStatusCode();
        var rid = await Flow.Release(admin, "Rev", "2027-01-21", "Musterbank AG");
        var created = await Json(await admin.PostAsJsonAsync($"/api/releases/{rid}/autopilot", new { keys = (string[]?)null }));
        var eid = created.GetProperty("created")[0].GetInt64();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/entries/{eid}/confirm", new { rev = 99, accept = Array.Empty<string>() })).StatusCode);

        var e = await admin.GetFromJsonAsync<JsonElement>($"/api/entries/{eid}");
        var body = new
        {
            category = "Fehlerbehebung", title = e.GetProperty("title").GetString(), description = "Druckdienst gewartet.", impact = "Druckdienst",
            reference = "CHG 80001", owner = "P. Muster", testEvidence = "Testdruck ok", rollback = "Getestet", rev = e.GetProperty("rev").GetInt64(), confirm = false,
        };
        (await admin.PutAsJsonAsync($"/api/entries/{eid}", body)).EnsureSuccessStatusCode();
        // Speichern ohne ausdrückliche Bestätigung (z. B. nur Zielgruppen-Text im Board) bestätigt nicht.
        var stack = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/confirm");
        Assert.Equal(1, stack.GetProperty("cards").GetArrayLength());
        // Unbestätigte Vorschläge lassen sich nicht freigeben (sonst wäre die Vier-Augen-Regel umgangen).
        (await admin.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" })).EnsureSuccessStatusCode();
        var pruefer = _app.As("pruefer", "Prüfer");
        Assert.Equal(HttpStatusCode.Conflict, (await pruefer.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben" })).StatusCode);
        e = await admin.GetFromJsonAsync<JsonElement>($"/api/entries/{eid}");
        (await admin.PutAsJsonAsync($"/api/entries/{eid}", body with { rev = e.GetProperty("rev").GetInt64(), confirm = true })).EnsureSuccessStatusCode();
        stack = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/confirm");
        Assert.Equal(0, stack.GetProperty("cards").GetArrayLength());
    }

    [Fact]
    public async Task Inventar_liefert_neue_Updates_und_Versionen_fuer_den_Autopiloten()
    {
        var admin = _app.Admin();
        await App(admin, "Virenschutz", "Musterbank AG", "8.4.2");
        await Flow.Release(admin, "Vorher", "2026-12-17", "Musterbank AG");
        var rid = await Flow.Release(admin, "Januar", "2027-01-21", "Musterbank AG");
        var before = Inventory("SRV-A", "10-12-2026 10:00:00", [("Virenschutz", "8.4.2")], ["KB5000001"]);
        var after = Inventory("SRV-A", "08-01-2027 10:00:00", [("Virenschutz", "8.5.0")], ["KB5000001", "KB5000002"]);
        foreach (var (name, json) in new[] { ("a.json", before), ("b.json", after) })
            (await admin.PostAsync($"/api/apps/inventory/read?name={name}&customer=Musterbank%20AG", new StringContent(json))).EnsureSuccessStatusCode();
        // Dieselbe Datei nochmals: wird nur einmal gespeichert.
        (await admin.PostAsync($"/api/apps/inventory/read?name=b.json&customer=Musterbank%20AG", new StringContent(after))).EnsureSuccessStatusCode();
        Assert.Equal(2, Db.Query("SELECT COUNT(*) FROM inventory_snapshots", r => r.GetInt64(0)).Single());

        var plan = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/autopilot");
        var titles = plan.GetProperty("proposals").EnumerateArray().Select(p => p.GetProperty("title").GetString()).ToList();
        Assert.Contains("Virenschutz 8.4.2 → 8.5.0", titles);
        var kb = plan.GetProperty("proposals").EnumerateArray().Single(p => p.GetProperty("key").GetString()!.StartsWith("kb:"));
        Assert.Equal("kb:KB5000002", kb.GetProperty("key").GetString());
    }

    // ---------- Rhythmus ----------

    [Fact]
    public async Task Rhythmus_legt_jeden_Termin_nur_einmal_an()
    {
        var admin = _app.Admin();
        var id = await Flow.Id(await admin.PostAsJsonAsync("/api/customers", new { name = "Rhythmus AG" }));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/customers/{id}", new { rhythmNth = 3 })).StatusCode);
        (await admin.PutAsJsonAsync($"/api/customers/{id}", new { rhythmNth = 3, rhythmWeekday = 4, rhythmLead = 21, announce = new[] { 7, 1 } })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync($"/api/customers/{id}/contacts", new { name = "IT", email = "it@rhythmus.example", audience = "it" })).EnsureSuccessStatusCode();

        Assert.Empty(Autopilot.RunRhythms(Db, new DateOnly(2026, 12, 20))); // 21.01. ist noch 32 Tage entfernt
        var run = Assert.Single(Autopilot.RunRhythms(Db, new DateOnly(2027, 1, 5)));
        Assert.Equal("2027-01-21", run.Planned);
        var r = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{run.ReleaseId}");
        Assert.Equal("Rhythmus 2027.01.21", r.GetProperty("release").GetProperty("name").GetString());
        Assert.Equal("7,1", Db.Query("SELECT announce FROM releases WHERE id=$a", x => x.GetString(0), run.ReleaseId).Single());
        Assert.Equal(1, Db.Query("SELECT COUNT(*) FROM recipients WHERE release_id=$a", x => x.GetInt64(0), run.ReleaseId).Single());
        Assert.Contains("Release vom Rhythmus angelegt", await admin.GetStringAsync("/api/audit"));

        Assert.Empty(Autopilot.RunRhythms(Db, new DateOnly(2027, 1, 6)));
        // Gelöscht bleibt gelöscht: derselbe Termin wird nicht neu angelegt.
        (await admin.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/releases/{run.ReleaseId}") { Content = JsonContent.Create(new { confirm = "Rhythmus 2027.01.21" }) })).EnsureSuccessStatusCode();
        Assert.Empty(Autopilot.RunRhythms(Db, new DateOnly(2027, 1, 7)));
        // Nächster Termin im Februar.
        Assert.Equal("2027-02-18", Assert.Single(Autopilot.RunRhythms(Db, new DateOnly(2027, 1, 30))).Planned);
    }

    [Fact]
    public async Task Rhythmus_mit_langem_Vorlauf_legt_alle_Termine_an()
    {
        var admin = _app.Admin();
        var id = await Flow.Id(await admin.PostAsJsonAsync("/api/customers", new { name = "Vorlauf AG" }));
        (await admin.PutAsJsonAsync($"/api/customers/{id}", new { rhythmNth = 1, rhythmWeekday = 1, rhythmLead = 70 })).EnsureSuccessStatusCode();
        var runs = Autopilot.RunRhythms(Db, new DateOnly(2027, 1, 1));
        Assert.Equal(["2027-01-04", "2027-02-01", "2027-03-01"], runs.Select(r => r.Planned).ToArray());
    }

    [Theory]
    [InlineData("/Date(999999999999)/")]
    [InlineData("kein Datum")]
    public void Unsinniges_Datum_ergibt_kein_Datum(string value) => Assert.Null(Autopilot.ParseDate(value));

    // ---------- Soll/Ist ----------

    [Fact]
    public async Task Soll_Ist_erkennt_Abweichung_und_Ungeplantes_und_kommt_ins_Nachweis_Paket()
    {
        var admin = _app.Admin();
        await App(admin, "Virenschutz", "Musterbank AG", "8.4.2");
        await App(admin, "Druckdienst", "Musterbank AG", "3.2");
        var rid = await Flow.Release(admin, "Soll Ist", "2026-12-19", "Musterbank AG");
        var eid = await Flow.Entry(admin, rid, new
        {
            category = "Sicherheit", title = "Virenschutz 8.4.2 → 8.5.0", description = "Engine-Update und KB5000009 installieren.", impact = "Virenschutz",
            reference = "CHG 4711", owner = "S. Brunner", testEvidence = "Test ok", rollback = "Getestet", impactLevel = "Gering", downtime = "Keine",
            textBusiness = "Schutz aktuell.", textTech = "Engine 8.5.0", textMgmt = "",
        });
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/releases/{rid}/verify/seal", null)).StatusCode); // noch nicht versiegelt
        (await admin.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" })).EnsureSuccessStatusCode();
        var approver = _app.As("freigeber", "Prüfer", "Freigeber");
        (await approver.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben" })).EnsureSuccessStatusCode();
        (await approver.PostAsync($"/api/releases/{rid}/approve", null)).EnsureSuccessStatusCode();

        var files = new[]
        {
            Inventory("SRV-A", "10-12-2026 10:00:00", [("Virenschutz", "8.4.2"), ("Druckdienst", "3.2")], ["KB5000001"]),
            Inventory("SRV-A", "20-12-2026 06:10:00", [("Virenschutz", "8.5.0"), ("Druckdienst", "3.3")], ["KB5000001", "KB5000009", "KB5000010"]),
            Inventory("SRV-B", "10-12-2026 10:00:00", [("Virenschutz", "8.4.2")], []),
            Inventory("SRV-B", "20-12-2026 06:10:00", [("Virenschutz", "8.4.2")], ["KB5000009"]),
        };
        for (var i = 0; i < files.Length; i++)
            (await admin.PostAsync($"/api/releases/{rid}/verify/read?name=inv{i}.json", new StringContent(files[i]))).EnsureSuccessStatusCode();

        var v = (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/verify")).GetProperty("result");
        var rows = v.GetProperty("rows").EnumerateArray().ToList();
        JsonElement Row(string name) => rows.First(r => r.GetProperty("name").GetString()!.StartsWith(name));
        Assert.Equal("deviation", Row("Virenschutz").GetProperty("result").GetString());
        Assert.Contains("SRV-B", Row("Virenschutz").GetProperty("detail").GetString());
        Assert.Equal("ok", Row("KB5000009").GetProperty("result").GetString());
        Assert.Equal("unplanned", Row("Druckdienst").GetProperty("result").GetString());
        Assert.Equal("unplanned", Row("KB5000010").GetProperty("result").GetString());

        var seal = await Json(await admin.PostAsync($"/api/releases/{rid}/verify/seal", null));
        Assert.Equal(64, seal.GetProperty("hash").GetString()!.Length);
        Assert.Contains("Soll/Ist als Nachweis versiegelt", await admin.GetStringAsync("/api/audit"));
        var zip = EvidencePack.Build(Db, rid)!;
        using var archive = new ZipArchive(new MemoryStream(zip));
        Assert.Contains(archive.Entries, e => e.Name.StartsWith("soll-ist-"));
        var sums = new StreamReader(archive.GetEntry("SHA256SUMS.txt")!.Open()).ReadToEnd();
        Assert.Contains("soll-ist.csv", sums);
    }
}
