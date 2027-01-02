using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using ReleaseMaster.Api;
using ReleaseMaster.Auth;
using ReleaseMaster.Data;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Befunde der Gesamtprüfung vom 2.1.2027.</summary>
public sealed class Review14Tests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Freigeben_verlangt_die_Revision()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "R14 Revision");
        var eid = await Flow.Entry(admin, rid);
        (await admin.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" })).EnsureSuccessStatusCode();
        var pruefer = app.As("r14-pruefer", "Prüfer");
        Assert.Equal(HttpStatusCode.BadRequest, (await pruefer.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben" })).StatusCode);
        (await pruefer.Approve(eid)).EnsureSuccessStatusCode();
    }

    [Fact]
    public void Unbekannte_AD_Gruppe_entzieht_niemandem_die_Rolle()
    {
        using var d = new TempData();
        var loader = new RoleLoader(d.Db, new ConfigurationBuilder().Build(), new AuthState(AuthModes.Windows));
        d.Db.Write(tx =>
        {
            foreach (var login in new[] { "a", "b", "c" }) tx.Exec("INSERT INTO users(login, display, roles) VALUES($a,$a,'Administrator')", login);
            return 0;
        });
        foreach (var login in new[] { "a", "b", "c" })
        {
            var u = Users.Find(d.Db, login)!;
            loader.SyncAdminGroup(u, Roles.Parse(u.Roles).ToList(), member: false, "RM-Admims", groupKnown: false);
        }
        Assert.All(d.Db.Query("SELECT roles FROM users", r => r.GetString(0)), r => Assert.Contains("Administrator", r));
        // Bekannte Gruppe: wie bisher, nur die letzte Person behält die Rolle.
        var first = Users.Find(d.Db, "a")!;
        loader.SyncAdminGroup(first, Roles.Parse(first.Roles).ToList(), member: false, "RM-Admins");
        Assert.DoesNotContain("Administrator", Users.Find(d.Db, "a")!.Roles);
    }

    [Fact]
    public async Task Kunde_umbenennen_nimmt_andere_Schreibweise_mit_Umlaut_mit()
    {
        var admin = app.Admin();
        await Flow.Release(admin, "R14 Umlaut", customer: "Müller R14 AG");
        (await admin.PostAsJsonAsync("/api/apps", new { name = "Kernbank R14", customer = "MÜLLER R14 AG", status = "Aktiv" })).EnsureSuccessStatusCode();
        var db = app.OpenDb();
        var cid = db.Query("SELECT id FROM customers WHERE name=$a", r => r.GetInt64(0), "Müller R14 AG").Single();
        (await admin.PutAsJsonAsync($"/api/customers/{cid}/name", new { name = "Mueller R14 AG" })).EnsureSuccessStatusCode();
        Assert.Equal("Mueller R14 AG", db.Query("SELECT customer FROM applications WHERE name=$a", r => r.GetString(0), "Kernbank R14").Single());
    }

    [Fact]
    public async Task Neuer_Termin_haelt_die_alte_Nachbetrachtung_im_Audit_fest()
    {
        var (rid, approver) = await Flow.SealedRelease(app, "R14 Zweiter Anlauf");
        var admin = app.Admin();
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/live/steps", new { steps = new object[] { new { time = "06:00", title = "Wartungsseite an", who = "IT" } } })).EnsureSuccessStatusCode();
        (await approver.PostAsync($"/api/releases/{rid}/live/start", null)).EnsureSuccessStatusCode();
        (await approver.PostAsJsonAsync($"/api/releases/{rid}/live/rollback", new { reason = "Datenbank antwortet nicht" })).EnsureSuccessStatusCode();
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Zurückgerollt", issues = "Migration lief 4 Stunden", lesson = "Migration mit Produktionsmenge testen" })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/planned", new { planned = "2026-12-28" })).EnsureSuccessStatusCode();
        var detail = app.OpenDb().Query("SELECT detail FROM audit WHERE action='Nachbetrachtung zurückgesetzt' ORDER BY id DESC", r => r.GetString(0)).First();
        Assert.Contains($"Release #{rid}", detail);
        Assert.Contains("Migration lief 4 Stunden", detail);
        Assert.Contains("Migration mit Produktionsmenge testen", detail);
    }

    [Fact]
    public async Task Zweimal_zugleich_verteilen_schickt_einen_Link()
    {
        var (rid, _) = await Flow.SealedRelease(app, "R14 Verteilen");
        var admin = app.Admin();
        (await admin.PostAsJsonAsync($"/api/releases/{rid}/recipients", new { name = "Eva", email = "eva-r14@kunde.example", audience = "it" })).EnsureSuccessStatusCode();
        var a = admin.PostAsync($"/api/releases/{rid}/send", null);
        var b = admin.PostAsync($"/api/releases/{rid}/send", null);
        (await a).EnsureSuccessStatusCode(); (await b).EnsureSuccessStatusCode();
        Assert.Equal(1, app.OpenDb().Query("SELECT COUNT(*) FROM audit WHERE action='Verteilt' AND detail LIKE $a", r => r.GetInt64(0), $"Release #{rid},%").Single());
    }

    [Fact]
    public async Task Import_mit_leeren_Zeilen_aus_dem_Browser_gibt_keinen_Serverfehler()
    {
        var admin = app.Admin();
        var r = await admin.PostAsJsonAsync("/api/apps/import/preview", new { file = "a.xlsx", table = "T", header = new string?[] { "Name", null }, rows = new string?[]?[] { null, ["App", null] }, mapping = new[] { "Name", "Nicht übernehmen" } });
        Assert.NotEqual(HttpStatusCode.InternalServerError, r.StatusCode);
        var c = await admin.PostAsJsonAsync("/api/customers/import/preview", new { file = "k.xlsx", tables = new object?[] { null } });
        Assert.NotEqual(HttpStatusCode.InternalServerError, c.StatusCode);
    }

    [Fact]
    public void Einrichtungscode_aus_leerer_Datei_gilt_nicht()
    {
        using var d = new TempData();
        File.WriteAllText(Path.Combine(d.Dir, "ersteinrichtung.txt"), "");
        var code = AuthSetup.EnsureSetupCode(d.Dir);
        Assert.Equal(12, code.Length);
        Assert.Equal(code, AuthSetup.EnsureSetupCode(d.Dir));
    }

    [Fact]
    public async Task Firmenkonto_ohne_feste_Kennung_gilt_nach_dem_Binden_nicht_mehr()
    {
        using var d = new TempData();
        var loader = new RoleLoader(d.Db, new ConfigurationBuilder().Build(), new AuthState(AuthModes.Oidc));
        d.Db.Write(tx => { tx.Exec("INSERT INTO users(login, display, roles) VALUES('berta@firma.example', 'Berta', 'Administrator')"); return 0; });
        static ClaimsPrincipal Token(string? sub) => new(new ClaimsIdentity(
            new[] { new Claim("preferred_username", "berta@firma.example") }.Concat(sub is null ? [] : [new Claim("sub", sub)]), "oidc", "preferred_username", ClaimTypes.Role));
        Assert.True((await loader.TransformAsync(Token("sub-berta"))).IsInRole(Roles.Admin));
        Assert.False((await loader.TransformAsync(Token(null))).IsInRole(Roles.Admin));
        Assert.True((await loader.TransformAsync(Token("sub-berta"))).IsInRole(Roles.Admin));
    }

    [Fact]
    public async Task Lokaler_Assistent_nicht_auf_automatisch_vergebenen_Adressen()
    {
        Assert.NotNull(await NetGuard.LocalAssistantProblem("http://169.254.169.254/latest", CancellationToken.None));
        Assert.Null(await NetGuard.LocalAssistantProblem("http://127.0.0.1:11434/v1", CancellationToken.None));
        Assert.Null(await NetGuard.LocalAssistantProblem("http://10.1.2.3:8000/v1", CancellationToken.None));
    }

    [Fact]
    public void Umzug_meldet_Applikationen_die_sich_nur_in_Gross_und_klein_unterscheiden()
    {
        using var c = new SqliteConnection("Data Source=:memory:");
        c.Open();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "CREATE TABLE applications(name TEXT, customer TEXT); INSERT INTO applications VALUES('Börse','Bank A'),('Börse','Bank B')";
            cmd.ExecuteNonQuery();
        }
        Assert.Null(DbCopy.CaseClash(c));
        using (var cmd = c.CreateCommand()) { cmd.CommandText = "INSERT INTO applications VALUES('BÖRSE','Bank A')"; cmd.ExecuteNonQuery(); }
        Assert.Contains("Applikationen", DbCopy.CaseClash(c));
    }

    [Fact]
    public void Aenderungen_seit_der_Freigabe_nennen_Verantwortlich_und_Testnachweis()
    {
        var a = new SealedEntry("CHG 4711", "Neu", "T", "D", "", "", "SAP", "Anna", "Test in UAT ok", "Getestet", "Mittel", "Keine", "Mittel");
        var b = a with { Owner = "Bernd", TestEvidence = "", Downtime = "2 h" };
        var row = Assert.Single(ReleaseDiff.Compare([a], [b]));
        Assert.Contains("Verantwortlich", row.Fields);
        Assert.Contains("Testnachweis", row.Fields);
        Assert.Contains("Unterbrechung", row.Fields);
    }

    [Fact]
    public void Pdf_ersetzt_Zeichen_die_die_Schrift_nicht_kennt()
    {
        Assert.Equal("Zürich – «ok» 1 → 2", PdfArchive.Printable("Zürich – «ok» 1 → 2"));
        Assert.Equal("Start ? fertig ?", PdfArchive.Printable("Start 🚀 fertig 👍🏽"));
        Assert.Equal("?", PdfArchive.Printable("日本語のテキスト"));
        Assert.Equal("a\nb", PdfArchive.Printable("a\nb"));
        // Rendern bricht nicht, auch nicht mit einem Kasten über mehrere Seiten.
        var entries = Enumerable.Range(0, 12).Select(i => new SealedEntry("CHG " + i, "Breaking Change", "Umstellung 🚀 " + i,
            string.Concat(Enumerable.Repeat("Lorem ipsum dolor sit amet ", 60)), "", "", "", "", "", "", "Hoch", "2 h", "Hoch", "Für die Leitung")).ToArray();
        var pdf = PdfArchive.Render(new SealedRelease(1, "R", "K", "1.0", "2027-01-12", "a", ["b"], "2027-01-01T00:00:00Z", entries), "ABC");
        Assert.True(pdf.Length > 1000);
    }

    private static MemoryStream Zip(string name, string content)
    {
        var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            using var w = new StreamWriter(z.CreateEntry(name).Open(), new UTF8Encoding(false));
            w.Write(content);
        }
        ms.Position = 0;
        return ms;
    }

    [Fact]
    public void Excel_Zahlen_erscheinen_wie_in_Excel()
    {
        const string ns = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"";
        static string T(string r, string v) => $"<c r=\"{r}\" t=\"inlineStr\"><is><t>{v}</t></is></c>";
        var sheet = $"<worksheet {ns}><sheetData><row r=\"1\">{T("A1", "Name")}{T("B1", "Version")}{T("C1", "Nummer")}</row>"
            + $"<row r=\"2\">{T("A2", "App")}<c r=\"B2\"><v>2.2999999999999998</v></c><c r=\"C2\"><v>123456789012345678</v></c></row>"
            + $"<row r=\"3\">{T("A3", "App2")}<c r=\"B3\"><v>1.2E-2</v></c><c r=\"C3\" t=\"e\"><v>#N/A</v></c></row></sheetData></worksheet>";
        var rows = TableReader.Read("a.xlsx", Zip("xl/worksheets/sheet1.xml", sheet)).Single().Rows;
        Assert.Equal("2.3", rows[0][1]);
        Assert.Equal("123456789012345678", rows[0][2]);
        Assert.Equal("0.012", rows[1][1]);
        Assert.Equal("", rows[1].Length > 2 ? rows[1][2] : "");
        Assert.False(XlsxStyles.LooksLikeDate("[h]:mm"));
        Assert.True(XlsxStyles.LooksLikeDate("dd.mm.yyyy"));
    }

    [Fact]
    public void Word_Zeilenumbruch_in_der_Zelle_klebt_nicht_zusammen()
    {
        const string w = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";
        var doc = $"<w:document {w}><w:body><w:tbl>"
            + "<w:tr><w:tc><w:p><w:r><w:t>Name</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Beschreibung</w:t></w:r></w:p></w:tc></w:tr>"
            + "<w:tr><w:tc><w:p><w:r><w:t>SAP ERP</w:t><w:br/><w:t>Produktion</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Spalte A</w:t><w:tab/><w:t>Spalte B</w:t></w:r></w:p></w:tc></w:tr>"
            + "</w:tbl></w:body></w:document>";
        var row = TableReader.Read("a.docx", Zip("word/document.xml", doc)).Single().Rows[0];
        Assert.DoesNotContain("ERPProduktion", row[0]);
        Assert.Equal("Spalte A Spalte B", row[1]);
    }
}

/// <summary>Tests mit Changes aus dem Ticket-System: je Test eine eigene Datenbank, sonst gälte das CAB-Gate auch für die anderen.</summary>
public sealed class Review14TicketTests : IDisposable
{
    private readonly AppFactory app = new();
    public void Dispose() => app.Dispose();

    private static object Body(string reference = "") => new
    {
        category = "Sicherheit", title = "Patch", description = "d", reference, owner = "S. Brunner", testEvidence = "Protokoll", rollback = "Getestet",
        impactLevel = "Gering", downtime = "Keine", textBusiness = "x", textTech = "y", textMgmt = "z", cabException = "Notfallwartung ohne CAB",
    };

    [Fact]
    public async Task Applikation_aus_Tickets_zaehlt_als_Mitarbeit()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "R14 Tickets", customer: "Musterbank R14");
        var ebank = await Flow.Id(await admin.PostAsJsonAsync("/api/apps", new { name = "E-Banking R14", customer = "Musterbank R14", status = "Aktiv" }));
        app.Sql("""INSERT INTO heat_changes(number, status, subject, source, fetched_at, extra) VALUES ('471114','Approved','Patch','Export','2026-12-01','{"Service":"E-Banking R14"}')""");
        var eid = await Flow.Entry(admin, rid, Body("CHG 471114"));
        (await admin.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" })).EnsureSuccessStatusCode();
        (await app.As("r14-p2", "Prüfer").Approve(eid)).EnsureSuccessStatusCode();
        var beides = app.As("r14-beides", "Autor", "Freigeber");
        (await beides.PostAsync($"/api/releases/{rid}/approve", null)).EnsureSuccessStatusCode();
        (await beides.PostAsJsonAsync($"/api/releases/{rid}/app-suggestions/apply", new { appIds = new[] { ebank } })).EnsureSuccessStatusCode();
        Assert.Contains("r14-beides", ReleaseApi.Authors(app.OpenDb(), rid));
        Assert.False((await beides.PostAsync($"/api/releases/{rid}/approve", null)).IsSuccessStatusCode);
    }

    [Fact]
    public async Task Export_aktualisiert_einen_Change_dessen_Abgleich_veraltet_ist()
    {
        var admin = app.Admin();
        var db = app.OpenDb();
        HeatStore.Save(db, [new HeatChange("7770114", "Requested", "A"), new HeatChange("7770115", "Requested", "B")], "Heat", "System", "2 Changes");
        db.Write(tx => { tx.Exec("UPDATE heat_changes SET fetched_at=$a WHERE number='7770114'", AppClock.UtcNow.AddDays(-2).ToString("o")); return 0; });
        var csv = new ByteArrayContent(Encoding.UTF8.GetBytes("ChangeNumber;Status;Subject\n7770114;Approved;A\n7770115;Approved;B\n"));
        (await admin.PostAsync("/api/heat/import?name=r14.csv&commit=true", csv)).EnsureSuccessStatusCode();
        string Status(string n) => db.Query("SELECT status FROM heat_changes WHERE number=$a", r => r.GetString(0), n).Single();
        Assert.Equal("Approved", Status("7770114"));
        // Frisch aus dem Abgleich: dort entscheidet weiter das Ticket-System.
        Assert.Equal("Requested", Status("7770115"));
    }
}
