using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Configuration;
using ReleaseMaster.Auth;
using ReleaseMaster.Backup;
using ReleaseMaster.Domain;
using ReleaseMaster.Update;

namespace ReleaseMaster.Tests;

/// <summary>Befunde aus der unabhängigen Sicherheitsprüfung vom 8.12.2026.</summary>
public sealed class SecurityReviewApiTests(AppFactory app) : IClassFixture<AppFactory>
{
    private readonly HttpClient _http = app.Admin();

    private async Task<HttpStatusCode> Post(string header, string value)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/releases") { Content = JsonContent.Create(new { name = "CSRF", planned = "" }) };
        req.Headers.TryAddWithoutValidation(header, value);
        return (await _http.SendAsync(req)).StatusCode;
    }

    [Theory]
    [InlineData("Sec-Fetch-Site", "cross-site")]
    [InlineData("Sec-Fetch-Site", "same-site")]
    [InlineData("Origin", "https://boese.example")]
    [InlineData("Origin", "null")]
    public async Task Aendernde_Anfrage_von_fremder_Seite_wird_abgewiesen(string header, string value) =>
        Assert.Equal(HttpStatusCode.Forbidden, await Post(header, value));

    [Theory]
    [InlineData("Sec-Fetch-Site", "same-origin")]
    [InlineData("Sec-Fetch-Site", "none")]
    [InlineData("Origin", "http://localhost")]
    public async Task Anfrage_von_der_eigenen_Seite_geht_durch(string header, string value) =>
        Assert.Equal(HttpStatusCode.OK, await Post(header, value));

    [Fact]
    public async Task Lesen_von_fremder_Seite_bleibt_erlaubt()
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.OK, (await _http.SendAsync(req)).StatusCode);
    }

    [Fact]
    public async Task Einstellung_ohne_Wert_gibt_400_statt_500()
    {
        var r = await _http.PutAsync("/api/settings", new StringContent("{\"General:BaseUrl\":null}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task Ueberlanger_Benutzername_landet_nicht_im_Audit_Trail()
    {
        var login = new string('x', 5000);
        var r = await app.CreateClient().PostAsJsonAsync("/api/auth/login", new { login, password = "egal" });
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        var audit = await _http.GetStringAsync("/api/audit");
        Assert.DoesNotContain(login, audit);
    }
}

public sealed class SecurityReviewTests
{
    private static byte[] Zip(params (string Path, string Xml)[] parts)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (path, xml) in parts) { using var w = new StreamWriter(zip.CreateEntry(path).Open()); w.Write(xml); }
        return ms.ToArray();
    }

    private const string S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static byte[] Sheet(string sheetData, string before = "") =>
        Zip(("xl/worksheets/sheet1.xml", $"{before}<worksheet xmlns=\"{S}\"><sheetData>{sheetData}</sheetData></worksheet>"));
    private static string Cell(string r, string v) => $"<c r=\"{r}\" t=\"inlineStr\"><is><t>{v}</t></is></c>";

    [Fact]
    public void Zelle_weit_rechts_sprengt_den_Speicher_nicht()
    {
        var file = Sheet($"<row r=\"1\">{Cell("A1", "Name")}{Cell("ZZZZZ1", "x")}</row><row r=\"2\">{Cell("A2", "a")}</row>");
        var e = Assert.Throws<ImportException>(() => TableReader.Read("a.xlsx", new MemoryStream(file)));
        Assert.Contains("Spalten", e.Message);
        Assert.Throws<ImportException>(() => Importer.Read("a.xlsx", new MemoryStream(file)));
    }

    [Fact]
    public void Leere_Zelle_weit_rechts_wird_uebergangen()
    {
        var file = Sheet($"<row r=\"1\">{Cell("A1", "Name")}<c r=\"XFD1\" s=\"1\"/></row><row r=\"2\">{Cell("A2", "a")}</row>");
        var t = Assert.Single(TableReader.Read("a.xlsx", new MemoryStream(file)));
        Assert.Equal(["Name"], t.Header);
    }

    [Fact]
    public void Datei_mit_DTD_wird_abgelehnt()
    {
        var file = Sheet($"<row r=\"1\">{Cell("A1", "&a;")}</row>", "<!DOCTYPE x [<!ENTITY a \"aaaaaaaaaa\">]>");
        Assert.Throws<ImportException>(() => TableReader.Read("a.xlsx", new MemoryStream(file)));
        Assert.Throws<ImportException>(() => Importer.Read("a.xlsx", new MemoryStream(file)));
    }

    [Fact]
    public void Entpackt_zu_grosse_Datei_wird_abgelehnt()
    {
        // 60 MB Leerzeichen lassen sich auf wenige Kilobyte packen.
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            using var w = zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Optimal).Open();
            w.Write(Encoding.UTF8.GetBytes($"<worksheet xmlns=\"{S}\"><sheetData>"));
            var blank = Encoding.UTF8.GetBytes(new string(' ', 1024 * 1024));
            for (var i = 0; i < 60; i++) w.Write(blank);
            w.Write(Encoding.UTF8.GetBytes("</sheetData></worksheet>"));
        }
        Assert.True(ms.Length < 1024 * 1024);
        var e = Assert.Throws<ImportException>(() => TableReader.Read("a.xlsx", new MemoryStream(ms.ToArray())));
        Assert.Contains("entpackt", e.Message);
    }

    [Fact]
    public void Kaputte_Verweise_geben_eine_Meldung_statt_eines_Absturzes()
    {
        var file = Zip(
            ("xl/workbook.xml", $"<workbook xmlns=\"{S}\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"A\" r:id=\"rId1\"/></sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship/><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/></Relationships>"),
            ("xl/sharedStrings.xml", $"<sst xmlns=\"{S}\"><si><t>Name</t></si></sst>"),
            ("xl/worksheets/sheet1.xml", $"<worksheet xmlns=\"{S}\"><sheetData><row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\" t=\"s\"><v>-1</v></c></row><row r=\"2\">{Cell("A2", "a")}</row></sheetData></worksheet>"));
        var t = Assert.Single(TableReader.Read("a.xlsx", new MemoryStream(file)));
        Assert.Equal("Name", t.Header[0]);
        Importer.Read("a.xlsx", new MemoryStream(file));
    }

    [Fact]
    public void Automatisches_Update_nur_im_Zeitfenster_nach_der_Uhrzeit()
    {
        var s = new UpdateSettings(true, true, new TimeOnly(3, 0), "a/b", "");
        var day = new DateTime(2026, 12, 8);
        Assert.True(UpdateScheduler.InstallDue(s, day.AddHours(3), null, true, false));
        Assert.True(UpdateScheduler.InstallDue(s, day.AddHours(4).AddMinutes(59), null, true, false));
        // Tagsüber gefundene Version: nicht mitten in der Arbeitszeit installieren.
        Assert.False(UpdateScheduler.InstallDue(s, day.AddHours(10), null, true, false));
        // Fenster über Mitternacht.
        var late = s with { Time = new TimeOnly(23, 30) };
        Assert.True(UpdateScheduler.InstallDue(late, day.AddMinutes(45), null, true, false));
        Assert.False(UpdateScheduler.InstallDue(late, day.AddHours(2), null, true, false));
    }

    private static ClaimsPrincipal Someone(string login) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.Name, login)], "Test"));

    private static async Task<bool> BecomesAdmin(TempData d, string mode, Dictionary<string, string?> cfg, string login)
    {
        var loader = new RoleLoader(d.Db, new ConfigurationBuilder().AddInMemoryCollection(cfg).Build(), new AuthState(mode));
        return (await loader.TransformAsync(Someone(login))).IsInRole(Roles.Admin);
    }

    [Fact]
    public async Task Erster_Besucher_wird_nicht_Administrator_wenn_eine_Admin_Gruppe_festgelegt_ist()
    {
        using var d = new TempData();
        Assert.False(await BecomesAdmin(d, AuthModes.Windows, new() { ["Auth:AdminGroup"] = @"BANK\RM-Admins" }, @"BANK\irgendwer"));
    }

    [Fact]
    public async Task Ohne_Vorgabe_wird_der_erste_Besucher_weiterhin_Administrator()
    {
        using var d = new TempData();
        Assert.True(await BecomesAdmin(d, AuthModes.Windows, new(), @"BANK\erste"));
        Assert.False(await BecomesAdmin(d, AuthModes.Windows, new(), @"BANK\zweite"));
    }

    [Fact]
    public void Sicherung_mit_kaputten_Einstellungen_wird_schon_bei_der_Pruefung_abgelehnt()
    {
        using var d = new TempData();
        d.AddRelease("R1");
        using var packed = new MemoryStream();
        Backups.Create(d.Db, d.Dir, packed, null);
        // Unverschlüsselte Sicherung: Kopf abnehmen, im ZIP settings.json durch Unsinn ersetzen, wieder verpacken.
        using var zipped = new MemoryStream();
        packed.Position = 0;
        BackupFile.Read(packed, zipped, null);
        using (var zip = new ZipArchive(zipped, ZipArchiveMode.Update, true))
        {
            zip.GetEntry("settings.json")?.Delete();
            using var w = new StreamWriter(zip.CreateEntry("settings.json").Open());
            w.Write("kein json");
        }
        zipped.Position = 0;
        using var ms = new MemoryStream();
        BackupFile.Write(zipped, ms, null);
        ms.Position = 0;
        Assert.Throws<BackupException>(() => Backups.Check(ms, null, Backups.WorkDir(d.Dir)));
        Assert.Equal(1, d.Db.Query("SELECT COUNT(*) FROM releases", r => r.GetInt32(0)).Single());
    }
}
