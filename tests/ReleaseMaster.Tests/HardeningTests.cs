using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using ReleaseMaster.Backup;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Härtung aus der unabhängigen Prüfung: fremde Seiten, präparierte Dateien, Anmeldung.</summary>
public sealed class HardeningApiTests(AppFactory app) : IClassFixture<AppFactory>
{
    private readonly HttpClient _http = app.Admin();

    private async Task<HttpStatusCode> Post(string? fetchSite, string? origin)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/releases") { Content = JsonContent.Create(new { name = "CSRF" }) };
        if (fetchSite is not null) req.Headers.Add("Sec-Fetch-Site", fetchSite);
        if (origin is not null) req.Headers.Add("Origin", origin);
        return (await _http.SendAsync(req)).StatusCode;
    }

    [Theory]
    [InlineData("cross-site", null)]
    [InlineData("same-site", null)]
    [InlineData(null, "https://boese.example")]
    [InlineData(null, "null")]
    public async Task Aendernde_Anfrage_von_fremder_Seite_wird_abgelehnt(string? fetchSite, string? origin) =>
        Assert.Equal(HttpStatusCode.Forbidden, await Post(fetchSite, origin));

    [Theory]
    [InlineData("same-origin", null)]
    [InlineData("none", null)]
    [InlineData(null, "http://localhost")]
    [InlineData(null, null)]
    public async Task Aendernde_Anfrage_der_eigenen_Oberflaeche_geht_durch(string? fetchSite, string? origin) =>
        Assert.Equal(HttpStatusCode.OK, await Post(fetchSite, origin));

    [Fact]
    public async Task Lesen_von_fremder_Seite_bleibt_moeglich_fuer_Links()
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        req.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.OK, (await _http.SendAsync(req)).StatusCode);
    }

    [Fact]
    public async Task Ueberlanger_Benutzername_landet_nicht_im_Audit_Trail()
    {
        var name = new string('x', 5000);
        var r = await app.CreateClient().PostAsJsonAsync("/api/auth/login", new { login = name, password = "egal" });
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        var audit = await _http.GetStringAsync("/api/audit");
        Assert.DoesNotContain(name, audit);
    }

    [Fact]
    public async Task Vorgegebener_Administrator_wird_nach_der_Einrichtung_nicht_mehr_genannt()
    {
        var status = await app.CreateClient().GetFromJsonAsync<System.Text.Json.JsonElement>("/api/auth/status");
        Assert.False(status.GetProperty("needsSetup").GetBoolean());
        Assert.Equal("", status.GetProperty("initialAdmin").GetString());
    }
}

public sealed class HardeningFileTests
{
    private const string S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    private static byte[] Zip(string path, Action<Stream> write)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            using var w = zip.CreateEntry(path, CompressionLevel.Optimal).Open();
            write(w);
        }
        return ms.ToArray();
    }

    private static byte[] Sheet(string sheetData, string after = "") =>
        Zip("xl/worksheets/sheet1.xml", w => w.Write(Encoding.UTF8.GetBytes($"<worksheet xmlns=\"{S}\"><sheetData>{sheetData}</sheetData>{after}</worksheet>")));

    [Fact]
    public void Zelle_in_riesiger_Spalte_sprengt_den_Speicher_nicht()
    {
        var file = Sheet("<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>Titel</t></is></c></row>" +
                         "<row r=\"2\"><c r=\"ZZZZZZ2\" t=\"inlineStr\"><is><t>x</t></is></c></row>");
        var before = GC.GetTotalAllocatedBytes(true);
        TableReader.Read("a.xlsx", new MemoryStream(file));
        try { Importer.Read("a.xlsx", new MemoryStream(file)); } catch (ImportException) { }
        Assert.True(GC.GetTotalAllocatedBytes(true) - before < 50_000_000);
    }

    [Fact]
    public void Viele_Zeilen_mit_Zelle_ganz_rechts_werden_abgelehnt()
    {
        var rows = new StringBuilder();
        for (var i = 1; i <= 2000; i++) rows.Append($"<row r=\"{i}\"><c r=\"XFD{i}\"><v>1</v></c></row>");
        var file = Sheet(rows.ToString());
        Assert.Throws<ImportException>(() => TableReader.Read("a.xlsx", new MemoryStream(file)));
        Assert.Throws<ImportException>(() => Importer.Read("a.xlsx", new MemoryStream(file)));
    }

    [Fact]
    public void Unzaehlige_verbundene_Bereiche_werden_abgelehnt()
    {
        var merges = new StringBuilder("<mergeCells>");
        for (var i = 0; i < 40; i++) merges.Append($"<mergeCell ref=\"A{1 + i * 5000}:GR{5000 + i * 5000}\"/>");
        var file = Sheet("<row r=\"1\"><c r=\"A1\"><v>1</v></c></row>", merges + "</mergeCells>");
        Assert.Throws<ImportException>(() => TableReader.Read("a.xlsx", new MemoryStream(file)));
    }

    [Fact]
    public void Immer_derselbe_verbundene_Bereich_wird_abgelehnt()
    {
        // Überlappende Bereiche lassen die Zahl der Zellen nicht wachsen, kosten aber jedes Mal eine Million Schreibvorgänge.
        var merges = new StringBuilder("<mergeCells>");
        for (var i = 0; i < 2000; i++) merges.Append("<mergeCell ref=\"A1:GS5001\"/>");
        var file = Sheet("<row r=\"1\"><c r=\"A1\"><v>1</v></c></row>", merges + "</mergeCells>");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Throws<ImportException>(() => TableReader.Read("a.xlsx", new MemoryStream(file)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"dauerte {watch.Elapsed}");
    }

    [Fact]
    public void Zip_Bombe_wird_abgebrochen_statt_entpackt()
    {
        // 200 MB Leerzeichen in einem Blatt: gepackt wenige hundert Kilobyte.
        var file = Zip("xl/worksheets/sheet1.xml", w =>
        {
            w.Write(Encoding.UTF8.GetBytes($"<worksheet xmlns=\"{S}\"><sheetData>"));
            var chunk = Encoding.UTF8.GetBytes(new string(' ', 1024 * 1024));
            for (var i = 0; i < 200; i++) w.Write(chunk);
            w.Write(Encoding.UTF8.GetBytes("</sheetData></worksheet>"));
        });
        Assert.True(file.Length < 2_000_000);
        Assert.Throws<ImportException>(() => TableReader.Read("a.xlsx", new MemoryStream(file)));
        Assert.Throws<ImportException>(() => Importer.Read("a.xlsx", new MemoryStream(file)));
        var docx = Zip("word/document.xml", w =>
        {
            var chunk = Encoding.UTF8.GetBytes(new string(' ', 1024 * 1024));
            w.Write(Encoding.UTF8.GetBytes("<doc>"));
            for (var i = 0; i < 200; i++) w.Write(chunk);
            w.Write(Encoding.UTF8.GetBytes("</doc>"));
        });
        Assert.Throws<ImportException>(() => TableReader.Read("a.docx", new MemoryStream(docx)));
        Assert.Throws<ImportException>(() => Importer.Read("a.docx", new MemoryStream(docx)));
    }

    [Fact]
    public void Datei_mit_DTD_wird_abgelehnt()
    {
        var file = Zip("word/document.xml", w => w.Write(Encoding.UTF8.GetBytes(
            "<!DOCTYPE d [<!ENTITY a \"aaaaaaaaaa\">]><d>&a;</d>")));
        Assert.Throws<ImportException>(() => TableReader.Read("a.docx", new MemoryStream(file)));
        Assert.Throws<ImportException>(() => Importer.Read("a.docx", new MemoryStream(file)));
    }

    [Fact]
    public void Aufraeumen_laesst_Server_mit_aehnlichem_Namen_in_Ruhe()
    {
        var folder = Path.Combine(Path.GetTempPath(), "rm-prune-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            for (var i = 1; i <= 3; i++) File.WriteAllText(Path.Combine(folder, $"ReleaseMaster_SRV_2026-12-0{i}_0200.rmbackup"), "x");
            for (var i = 1; i <= 3; i++) File.WriteAllText(Path.Combine(folder, $"ReleaseMaster_SRV_2_2026-12-0{i}_0200.rmbackup"), "x");
            Backups.Prune(folder, "ReleaseMaster_SRV_", 1);
            var left = Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(["ReleaseMaster_SRV_2026-12-03_0200.rmbackup", "ReleaseMaster_SRV_2_2026-12-01_0200.rmbackup",
                "ReleaseMaster_SRV_2_2026-12-02_0200.rmbackup", "ReleaseMaster_SRV_2_2026-12-03_0200.rmbackup"], left);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData("kein json")]
    [InlineData("[1,2]")]
    [InlineData("null")]
    public void Sicherung_mit_kaputten_Einstellungen_wird_schon_bei_der_Pruefung_abgelehnt(string settings)
    {
        using var a = new TempData();
        using var b = new TempData();
        a.AddRelease("R1");
        b.AddRelease("Bleibt");
        var file = Path.Combine(a.Dir, "test.rmbackup");
        using (var f = File.Create(file)) Backups.Create(a.Db, a.Dir, f, null);
        var zip = new MemoryStream();
        using (var f = File.OpenRead(file)) BackupFile.Read(f, zip, null);
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Update, true))
        {
            archive.GetEntry("settings.json")!.Delete();
            using var w = archive.CreateEntry("settings.json").Open();
            w.Write(Encoding.UTF8.GetBytes(settings));
        }
        zip.Position = 0;
        using (var f = File.Create(file)) BackupFile.Write(zip, f, null);
        using var input = File.OpenRead(file);
        Assert.Throws<BackupException>(() => Backups.Check(input, null, Backups.WorkDir(b.Dir)));
        Assert.Equal(["Bleibt"], b.Releases());
    }

    [Fact]
    public void Sicherungsdatei_ist_nur_fuer_den_Dienst_lesbar()
    {
        if (OperatingSystem.IsWindows()) return;
        var file = Path.Combine(Path.GetTempPath(), "rm-priv-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (Backups.CreatePrivate(file)) { }
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789ABCDEF0123456789abcdef0123456789ABCDEF", true)]
    [InlineData("=HYPERLINK(\"http://boese.example\")", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Datei_Hash_im_Audit_Trail_ist_ein_Hash_oder_nichts(string? hash, bool kept) =>
        Assert.Equal(kept ? hash : "nicht angegeben", Limits.Sha256(hash));
}
