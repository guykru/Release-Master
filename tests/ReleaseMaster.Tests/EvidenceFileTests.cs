using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ReleaseMaster.Backup;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Dokumente als Testnachweis: Prüfung der Dateiart, Grenzen, Rechte, Audit, Freigabe, Archiv-Sperre, Sicherung.</summary>
public sealed class EvidenceFileTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<<>>\nendobj\ntrailer\n<<>>\n%%EOF\n");

    private static async Task<HttpResponseMessage> Upload(HttpClient c, long eid, string name, byte[] content)
    {
        var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var req = new HttpRequestMessage(HttpMethod.Post, $"/api/entries/{eid}/files") { Content = body };
        req.Headers.Add("X-File-Name", Uri.EscapeDataString(name));
        return await c.SendAsync(req);
    }

    private static byte[] Office(string mainPart, bool macro = false)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            using (var w = new StreamWriter(zip.CreateEntry("[Content_Types].xml").Open()))
                w.Write(macro ? "<Types><Override ContentType=\"application/vnd.ms-word.document.macroEnabled.main+xml\"/></Types>" : "<Types/>");
            using (var w = new StreamWriter(zip.CreateEntry(mainPart).Open())) w.Write("<x/>");
            if (macro) using (var w = new StreamWriter(zip.CreateEntry("word/vbaProject.bin").Open())) w.Write("x");
        }
        return ms.ToArray();
    }

    [Theory]
    [InlineData("protokoll.pdf", "pdf")]
    [InlineData("Bildschirm.PNG", "png")]
    [InlineData("foto.jpeg", "jpg")]
    [InlineData("notiz.txt", "text")]
    [InlineData("mail.eml", "text")]
    public void Erlaubte_Arten_werden_am_Inhalt_erkannt(string name, string kind)
    {
        byte[] content = kind switch
        {
            "pdf" => Pdf,
            "png" => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0],
            "jpg" => [0xFF, 0xD8, 0xFF, 0xE0, 0, 0],
            _ => Encoding.UTF8.GetBytes("Test bestanden am 12.12.2026 – Grüsse"),
        };
        var (file, error) = EvidenceFiles.Check(name, content);
        Assert.Null(error);
        Assert.Equal(kind, file!.Kind);
    }

    [Fact]
    public void Word_und_Excel_nur_ohne_Makros()
    {
        Assert.Equal("docx", EvidenceFiles.Check("t.docx", Office("word/document.xml")).File?.Kind);
        Assert.Equal("xlsx", EvidenceFiles.Check("t.xlsx", Office("xl/workbook.xml")).File?.Kind);
        Assert.Null(EvidenceFiles.Check("t.docx", Office("word/document.xml", macro: true)).File);
        Assert.Null(EvidenceFiles.Check("t.docx", Office("xl/workbook.xml")).File);
        Assert.Null(EvidenceFiles.Check("t.docm", Office("word/document.xml")).File);
    }

    [Theory]
    [InlineData("setup.exe")]
    [InlineData("skript.ps1")]
    [InlineData("seite.html")]
    [InlineData("bild.svg")]
    [InlineData("archiv.zip")]
    [InlineData("ohne-endung")]
    public void Andere_Arten_werden_abgelehnt(string name) => Assert.Null(EvidenceFiles.Check(name, Pdf).File);

    [Fact]
    public void Endung_muss_zum_Inhalt_passen()
    {
        Assert.Null(EvidenceFiles.Check("getarnt.pdf", Encoding.ASCII.GetBytes("MZ\x90\0 Programm")).File);
        Assert.Null(EvidenceFiles.Check("bin.txt", [0x41, 0x00, 0x42]).File);
        Assert.Null(EvidenceFiles.Check("leer.pdf", []).File);
    }

    [Theory]
    [InlineData("C:\\Users\\x\\Protokoll.pdf", "Protokoll.pdf")]
    [InlineData("../../etc/test.pdf", "test.pdf")]
    [InlineData("a\r\nb\"c.pdf", "abc.pdf")]
    [InlineData("..pdf", "pdf")]
    public void Dateiname_wird_bereinigt(string raw, string clean) => Assert.Equal(clean, EvidenceFiles.CleanName(raw));

    [Fact]
    public async Task Hochladen_herunterladen_entfernen_mit_Audit_und_Revision()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Nachweis 1.0");
        var eid = await Flow.Entry(admin, rid);
        var before = (await admin.GetFromJsonAsync<JsonElement>($"/api/entries/{eid}")).GetProperty("rev").GetInt64();

        var up = await Upload(admin, eid, "Testprotokoll Ä.pdf", Pdf);
        Assert.Equal(HttpStatusCode.OK, up.StatusCode);
        var r = await up.Content.ReadFromJsonAsync<JsonElement>();
        var fid = r.GetProperty("file").GetProperty("id").GetInt64();
        Assert.Equal("Testprotokoll Ä.pdf", r.GetProperty("file").GetProperty("name").GetString());
        Assert.Equal(before + 1, r.GetProperty("rev").GetInt64());

        var list = await admin.GetFromJsonAsync<JsonElement>($"/api/entries/{eid}/files");
        Assert.Single(list.EnumerateArray());

        // Lesende dürfen herunterladen, immer als Anhang; das steht im Audit-Trail.
        var reader = app.As("leser-nachweis", "Leser");
        var dl = await reader.GetAsync($"/api/entries/{eid}/files/{fid}");
        Assert.Equal(HttpStatusCode.OK, dl.StatusCode);
        Assert.Equal(Pdf, await dl.Content.ReadAsByteArrayAsync());
        Assert.Equal("attachment", dl.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("application/pdf", dl.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.Forbidden, (await Upload(reader, eid, "x.pdf", Pdf)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"/api/entries/{eid}/files/{fid}")).StatusCode);
        // Eine Datei gehört zu genau einem Eintrag.
        var other = await Flow.Entry(admin, rid);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/entries/{other}/files/{fid}")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync($"/api/entries/{eid}/files/{fid}")).StatusCode);
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>($"/api/entries/{eid}/files")).EnumerateArray());

        var audit = app.Strings($"SELECT action || ' ' || detail FROM audit WHERE detail LIKE '%Dokument #{fid} %'");
        Assert.Contains(audit, a => a.StartsWith("Testnachweis hochgeladen") && a.Contains("SHA-256 ") && a.Contains($"Release #{rid}"));
        Assert.Contains(audit, a => a.StartsWith("Testnachweis heruntergeladen"));
        Assert.Contains(audit, a => a.StartsWith("Testnachweis entfernt"));
    }

    [Fact]
    public async Task Falsche_Art_und_zu_viele_Dateien_werden_abgewiesen()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Nachweis 2.0");
        var eid = await Flow.Entry(admin, rid);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(admin, eid, "virus.exe", Pdf)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(admin, eid, "getarnt.pdf", Encoding.ASCII.GetBytes("MZ Programm"))).StatusCode);
        for (var i = 0; i < EvidenceFiles.MaxPerEntry; i++) Assert.Equal(HttpStatusCode.OK, (await Upload(admin, eid, $"p{i}.pdf", Pdf)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Upload(admin, eid, "zuviel.pdf", Pdf)).StatusCode);
    }

    [Fact]
    public async Task Zu_grosse_Datei_wird_abgewiesen()
    {
        var admin = app.Admin();
        var eid = await Flow.Entry(admin, await Flow.Release(admin, "Nachweis 3.0"));
        var big = new byte[EvidenceFiles.MaxBytes + 1];
        Pdf.CopyTo(big, 0);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Upload(admin, eid, "gross.pdf", big)).StatusCode);
        // Knapp unter der Grenze geht (grösser als die allgemeine Grenze von 1 MB für Anfragen).
        var ok = new byte[2 * 1024 * 1024];
        Pdf.CopyTo(ok, 0);
        Assert.Equal(HttpStatusCode.OK, (await Upload(admin, eid, "mittel.pdf", ok)).StatusCode);
    }

    [Fact]
    public async Task Hochladen_hebt_eine_Freigabe_auf_wie_eine_Aenderung()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Nachweis 4.0");
        var eid = await Flow.Entry(admin, rid);
        (await admin.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" })).EnsureSuccessStatusCode();
        var approver = app.As("freigeber-nachweis", "Prüfer", "Freigeber");
        (await approver.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben" })).EnsureSuccessStatusCode();

        var r = await (await Upload(admin, eid, "nachtrag.pdf", Pdf)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("In Prüfung", r.GetProperty("status").GetString());
        Assert.Equal("In Prüfung", (await admin.GetFromJsonAsync<JsonElement>($"/api/entries/{eid}")).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Gesperrter_Eintrag_und_archiviertes_Release()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Nachweis 5.0");
        var eid = await Flow.Entry(admin, rid);
        var other = app.As("autor-nachweis", "Autor");
        (await other.PostAsync($"/api/entries/{eid}/lock", null)).EnsureSuccessStatusCode();
        Assert.Equal((HttpStatusCode)423, (await Upload(admin, eid, "x.pdf", Pdf)).StatusCode);
        (await other.PostAsync($"/api/entries/{eid}/unlock", null)).EnsureSuccessStatusCode();

        // Dokument vor der Freigabe hochladen, dann freigeben, versiegeln, archivieren.
        var arid = await Flow.Release(admin, "Nachweis Archiv");
        var aeid = await Flow.Entry(admin, arid);
        Assert.Equal(HttpStatusCode.OK, (await Upload(admin, aeid, "vorher.pdf", Pdf)).StatusCode);
        var fid = app.ScalarLong($"SELECT id FROM entry_files WHERE entry_id={aeid}");
        (await admin.PostAsJsonAsync($"/api/entries/{aeid}/move", new { status = "In Prüfung" })).EnsureSuccessStatusCode();
        var approver = app.As("freigeber-archiv", "Prüfer", "Freigeber");
        (await approver.PostAsJsonAsync($"/api/entries/{aeid}/move", new { status = "Freigegeben" })).EnsureSuccessStatusCode();
        (await approver.PostAsync($"/api/releases/{arid}/approve", null)).EnsureSuccessStatusCode();
        (await approver.PutAsJsonAsync($"/api/releases/{arid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        (await approver.PostAsync($"/api/releases/{arid}/archive", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await Upload(admin, aeid, "nachher.pdf", Pdf)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/entries/{aeid}/files/{fid}")).StatusCode);
        // Herunterladen bleibt möglich.
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/entries/{aeid}/files/{fid}")).StatusCode);
    }

    [Fact]
    public async Task Eintrag_entfernen_entfernt_seine_Dokumente()
    {
        var admin = app.Admin();
        var eid = await Flow.Entry(admin, await Flow.Release(admin, "Nachweis 6.0"));
        (await Upload(admin, eid, "weg.pdf", Pdf)).EnsureSuccessStatusCode();
        (await admin.DeleteAsync($"/api/entries/{eid}")).EnsureSuccessStatusCode();
        Assert.Equal(0, app.ScalarLong($"SELECT COUNT(*) FROM entry_files WHERE entry_id={eid}"));
    }

    [Fact]
    public void Sicherung_nimmt_Dokumente_mit()
    {
        using var a = new TempData();
        using var b = new TempData();
        a.Db.Write(tx =>
        {
            var rid = tx.Insert("INSERT INTO releases(name, customer, version, status, planned) VALUES('R','Bank','1','Entwurf','2026-12-15')");
            var eid = tx.Insert("INSERT INTO entries(release_id, category, title, description, impact, reference) VALUES($a,'Neu','T','D','','')", rid);
            tx.Insert("""
                INSERT INTO entry_files(entry_id, release_id, name, kind, content_type, size, sha256, uploaded_by, uploaded_at, content)
                VALUES($a,$b,'p.pdf','pdf','application/pdf',$c,'X','admin','2026-12-12T00:00:00Z',$d)
                """, eid, rid, (long)Pdf.Length, Pdf);
            return 0;
        });
        var file = Path.Combine(a.Dir, "t.rmbackup");
        using (var f = File.Create(file)) Backups.Create(a.Db, a.Dir, f, null);
        BackupPreview p;
        using (var f = File.OpenRead(file)) p = Backups.Check(f, null, Backups.WorkDir(b.Dir));
        Backups.Restore(b.Db, b.Dir, p, "admin");
        var restored = b.Db.Query("SELECT content FROM entry_files", r => (byte[])r.GetValue(0)).Single();
        Assert.Equal(Pdf, restored);
    }
}
