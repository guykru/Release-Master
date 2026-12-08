using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ReleaseMaster.Backup;
using ReleaseMaster.Domain;
using ReleaseMaster.Setup;

namespace ReleaseMaster.Tests;

/// <summary>Prüfung vom 8.12.2026, Paket 2: Sicherung, CSV und Excel-Datum.</summary>
public sealed class ReviewPackage2Tests
{
    private static byte[] Backup(TempData d, string? password = null)
    {
        using var ms = new MemoryStream();
        Backups.Create(d.Db, d.Dir, ms, password);
        return ms.ToArray();
    }

    private static BackupPreview Check(TempData d, byte[] file, string? password = null)
    {
        var p = Backups.Check(new MemoryStream(file), password, Backups.WorkDir(d.Dir));
        File.Delete(p.DbPath);
        return p;
    }

    [Fact]
    public void Eigene_Sicherung_wird_erkannt_fremde_und_veraenderte_nicht()
    {
        using var d = new TempData();
        using var other = new TempData();
        d.AddRelease("R1");
        var file = Backup(d);
        Assert.True(Check(d, file).OwnServer);
        Assert.False(Check(d, file).Encrypted);
        Assert.False(Check(other, file).OwnServer);

        // Ohne Passwort lässt sich der Inhalt samt Prüfwert neu schreiben. Die Herkunft stimmt danach nicht mehr.
        using var zipped = new MemoryStream();
        BackupFile.Read(new MemoryStream(file), zipped, null);
        using (var zip = new ZipArchive(zipped, ZipArchiveMode.Update, true))
        {
            var entry = zip.GetEntry("manifest.json")!;
            JsonNode manifest;
            using (var r = new StreamReader(entry.Open())) manifest = JsonNode.Parse(r.ReadToEnd())!;
            manifest["createdUtc"] = "2020-01-01T00:00:00.0000000Z";
            entry.Delete();
            using var w = new StreamWriter(zip.CreateEntry("manifest.json").Open());
            w.Write(manifest.ToJsonString());
        }
        zipped.Position = 0;
        using var changed = new MemoryStream();
        BackupFile.Write(zipped, changed, null);
        Assert.False(Check(d, changed.ToArray()).OwnServer);
    }

    [Fact]
    public void Wiederherstellen_vermerkt_Herkunft_und_ersetzten_Audit_Trail()
    {
        using var d = new TempData();
        using var other = new TempData();
        other.AddRelease("Fremd");
        d.AddRelease("Hier");
        var head = d.Db.Query("SELECT hash FROM audit ORDER BY id DESC LIMIT 1", r => r.GetString(0)).Single();
        var p = Backups.Check(new MemoryStream(Backup(other)), null, Backups.WorkDir(d.Dir));
        Backups.Restore(d.Db, d.Dir, p, "admin");
        var detail = d.Db.Query("SELECT detail FROM audit WHERE action='Sicherung wiederhergestellt'", r => r.GetString(0)).Single();
        Assert.Contains("nicht prüfbar", detail);
        Assert.Contains(head, detail);
    }

    [Fact]
    public void Geheimnis_des_Firmenkontos_nur_in_Sicherung_mit_Passwort()
    {
        using var d = new TempData();
        File.WriteAllText(AppConfig.PathIn(d.Dir), """{"Auth":{"Mode":"Oidc","Oidc":{"Authority":"https://login.example","ClientId":"abc","ClientSecret":"streng-geheim"}}}""");
        Assert.DoesNotContain("streng-geheim", Check(d, Backup(d)).SettingsJson);
        Assert.Contains("streng-geheim", Check(d, Backup(d, "ein-langes-passwort"), "ein-langes-passwort").SettingsJson);

        // Wiederherstellen einer Sicherung ohne Geheimnis lässt das hier eingetragene stehen.
        var p = Backups.Check(new MemoryStream(Backup(d)), null, Backups.WorkDir(d.Dir));
        Backups.Restore(d.Db, d.Dir, p, "admin");
        Assert.Equal("streng-geheim", (string?)AppConfig.ReadMerged(d.Dir)["Auth"]!["Oidc"]!["ClientSecret"]);
    }

    [Fact]
    public void CSV_mit_Zeilenumbruch_in_einer_Zelle_bleibt_eine_Zeile()
    {
        var csv = "Name;Beschreibung\r\nKernbank;\"erste Zeile\r\nzweite; Zeile mit \"\"Zitat\"\"\"\r\nPortal;kurz\r\n";
        var t = Assert.Single(TableReader.Read("a.csv", new MemoryStream(Encoding.UTF8.GetBytes(csv))));
        Assert.Equal(2, t.Rows.Count);
        Assert.Equal("erste Zeile\nzweite; Zeile mit \"Zitat\"", t.Rows[0][1].Replace("\r", ""));
        Assert.Equal([2, 4], t.Lines);
    }

    [Fact]
    public void CSV_aus_Excel_in_Windows_1252_behaelt_Umlaute()
    {
        var bytes = CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetBytes("Name;Ort\r\nZürcher Kernbank;Genève\r\n");
        var t = Assert.Single(TableReader.Read("a.csv", new MemoryStream(bytes)));
        Assert.Equal("Zürcher Kernbank", t.Rows[0][0]);
        Assert.Equal("Genève", t.Rows[0][1]);
        // UTF-8 mit und ohne Kennung bleibt richtig.
        var utf8 = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("Name;Ort\nZürich;x\n")).ToArray();
        Assert.Equal("Zürich", Assert.Single(TableReader.Read("a.csv", new MemoryStream(utf8))).Rows[0][0]);
        Assert.Equal("Name", Assert.Single(TableReader.Read("a.csv", new MemoryStream(utf8))).Header[0]);
    }

    [Fact]
    public void Excel_Datum_wird_als_Datum_gelesen_nicht_als_Zahl()
    {
        const string S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Put(string path, string xml) { using var w = new StreamWriter(zip.CreateEntry(path).Open()); w.Write(xml); }
            Put("xl/styles.xml", $"<styleSheet xmlns=\"{S}\"><numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"dd/mm/yyyy\\ hh:mm\"/></numFmts>" +
                "<cellXfs count=\"4\"><xf numFmtId=\"0\"/><xf numFmtId=\"14\"/><xf numFmtId=\"164\"/><xf numFmtId=\"4\"/></cellXfs></styleSheet>");
            Put("xl/worksheets/sheet1.xml", $"<worksheet xmlns=\"{S}\"><sheetData>" +
                "<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>Datum</t></is></c><c r=\"B1\" t=\"inlineStr\"><is><t>Zeit</t></is></c><c r=\"C1\" t=\"inlineStr\"><is><t>Zahl</t></is></c><c r=\"D1\" t=\"inlineStr\"><is><t>Betrag</t></is></c></row>" +
                "<row r=\"2\"><c r=\"A2\" s=\"1\"><v>46371</v></c><c r=\"B2\" s=\"2\"><v>46371.75</v></c><c r=\"C2\" s=\"0\"><v>46371</v></c><c r=\"D2\" s=\"3\"><v>1234.5</v></c></row>" +
                "</sheetData></worksheet>");
        }
        var t = Assert.Single(TableReader.Read("a.xlsx", new MemoryStream(ms.ToArray())));
        Assert.Equal(["15.12.2026", "15.12.2026 18:00", "46371", "1234.5"], t.Rows[0]);
    }

    [Theory]
    [InlineData("dd.mm.yyyy", true)]
    [InlineData("[$-807]d. mmmm yyyy", true)]
    [InlineData("hh:mm", true)]
    [InlineData("#,##0.00 \"Stunden\"", false)]
    [InlineData("0.00", false)]
    [InlineData("General", false)]
    public void Eigenes_Zahlenformat_als_Datum_erkennen(string code, bool date) => Assert.Equal(date, XlsxStyles.LooksLikeDate(code));
}

public sealed class BackupPasswordHeaderTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Passwort_mit_Umlauten_laesst_sich_beim_Wiederherstellen_angeben()
    {
        var admin = app.Admin();
        const string password = "Zürich-Genève-Köniz-1";
        var created = await admin.PostAsync("/api/backup/download", System.Net.Http.Json.JsonContent.Create(new { password }));
        created.EnsureSuccessStatusCode();
        var file = await created.Content.ReadAsByteArrayAsync();
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/backup/restore/check") { Content = new ByteArrayContent(file) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        req.Headers.Add("X-Backup-Password-B64", Convert.ToBase64String(Encoding.UTF8.GetBytes(password)));
        var r = await admin.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var preview = await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<JsonElement>(r.Content);
        Assert.True(preview.GetProperty("ownServer").GetBoolean());
        Assert.True(preview.GetProperty("encrypted").GetBoolean());
    }
}
