using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Security.Claims;
using Microsoft.Extensions.Configuration;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Sicherheitsprüfung 12.12.2026 (Security Guidance): Zellgrenze je Datei, Office-Nachweise ohne externe Vorlagen/OLE, Download nicht cross-site.</summary>
public sealed class SecurityReview8Tests(AppFactory app) : IClassFixture<AppFactory>
{
    private static byte[] Zip(params (string Name, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (name, content) in entries)
                using (var w = new StreamWriter(zip.CreateEntry(name).Open())) w.Write(content);
        return ms.ToArray();
    }

    private static byte[] Docx(int tables)
    {
        var body = new StringBuilder();
        for (var t = 0; t < tables; t++)
        {
            body.Append("<w:tbl>");
            for (var r = 0; r < TableReader.MaxRows; r++)
                body.Append("<w:tr><w:tc><w:tcPr><w:gridSpan w:val=\"50\"/></w:tcPr><w:p><w:r><w:t>x</w:t></w:r></w:p></w:tc></w:tr>");
            body.Append("</w:tbl>");
        }
        return Zip(("word/document.xml", $"<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>{body}</w:body></w:document>"));
    }

    [Fact]
    public void Zellgrenze_gilt_fuer_die_ganze_Datei()
    {
        // Je Tabelle 250 000 Zellen: zwei sind in Ordnung, neun zusammen über der Grenze von 2 Mio.
        Assert.Equal(2, TableReader.Read("ok.docx", new MemoryStream(Docx(2))).Count);
        Assert.Throws<ImportException>(() => TableReader.Read("gross.docx", new MemoryStream(Docx(9))));
    }

    private const string Rels = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">{0}</Relationships>";

    [Fact]
    public void Office_Nachweis_ohne_externe_Vorlage_und_OLE()
    {
        (string, string) types = ("[Content_Types].xml", "<Types/>");
        (string, string) doc = ("word/document.xml", "<x/>");
        var link = string.Format(Rels, "<Relationship Id=\"r1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink\" Target=\"https://example.org\" TargetMode=\"External\"/>");
        var template = string.Format(Rels, "<Relationship Id=\"r1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/attachedTemplate\" Target=\"https://boese.example/t.dotm\" TargetMode=\"External\"/>");
        var ole = string.Format(Rels, "<Relationship Id=\"r1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/oleObject\" Target=\"mhtml:https://boese.example/x!x\" TargetMode=\"External\"/>");

        Assert.Equal("docx", EvidenceFiles.Check("ok.docx", Zip(types, doc, ("word/_rels/document.xml.rels", link))).File?.Kind);
        Assert.Equal("docx", EvidenceFiles.Check("diagramm.docx", Zip(types, doc, ("word/embeddings/Microsoft_Excel_Worksheet.xlsx", "x"))).File?.Kind);
        Assert.Null(EvidenceFiles.Check("vorlage.docx", Zip(types, doc, ("word/_rels/settings.xml.rels", template))).File);
        Assert.Null(EvidenceFiles.Check("ole.docx", Zip(types, doc, ("word/_rels/document.xml.rels", ole))).File);
        Assert.Null(EvidenceFiles.Check("ole.docx", Zip(types, doc, ("word/embeddings/oleObject1.bin", "x"))).File);
        Assert.Null(EvidenceFiles.Check("ole.xlsx", Zip(types, ("xl/workbook.xml", "<x/>"), ("xl/embeddings/Paket.exe", "x"))).File);
    }

    [Fact]
    public async Task Download_von_fremder_Seite_wird_abgewiesen_und_nicht_protokolliert()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Nachweis cross-site");
        var eid = await Flow.Entry(admin, rid);
        var body = new ByteArrayContent(Encoding.ASCII.GetBytes("%PDF-1.7\n%%EOF\n"));
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var up = new HttpRequestMessage(HttpMethod.Post, $"/api/entries/{eid}/files") { Content = body };
        up.Headers.Add("X-File-Name", "p.pdf");
        var fid = (await (await admin.SendAsync(up)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("file").GetProperty("id").GetInt64();

        var cross = new HttpRequestMessage(HttpMethod.Get, $"/api/entries/{eid}/files/{fid}");
        cross.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.SendAsync(cross)).StatusCode);
        Assert.DoesNotContain(app.Strings($"SELECT action FROM audit WHERE detail LIKE '%Dokument #{fid} %'"), a => a == "Testnachweis heruntergeladen");

        var same = new HttpRequestMessage(HttpMethod.Get, $"/api/entries/{eid}/files/{fid}");
        same.Headers.Add("Sec-Fetch-Site", "same-origin");
        Assert.Equal(HttpStatusCode.OK, (await admin.SendAsync(same)).StatusCode);
    }

    [Fact]
    public async Task Bestaetigt_wird_nur_der_angezeigte_Antrag()
    {
        using var f = new AppFactory();
        var admin = f.Admin();
        var zweiter = f.As("zweit-b", "Administrator");
        // Rollen: angezeigt war «Freigeber», inzwischen beantragt ist «Administrator».
        var uid = await Flow.Id(await admin.PostAsJsonAsync("/api/users", new { login = "neu-b", roles = new[] { "Autor", "Administrator" }, password = AppFactory.Password }));
        Assert.Equal(HttpStatusCode.Conflict, (await zweiter.PostAsJsonAsync($"/api/users/{uid}/confirm", new { roles = new[] { "Freigeber" }, change = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await zweiter.PostAsync($"/api/users/{uid}/confirm", null)).StatusCode);
        Assert.DoesNotContain("Administrator", f.Strings($"SELECT roles FROM users WHERE id={uid}").Single());
        Assert.Equal(HttpStatusCode.OK, (await Flow.ConfirmUser(zweiter, uid)).StatusCode);

        // Freigaberegel: angezeigt war ein anderer Wert.
        (await admin.PutAsJsonAsync("/api/settings/author-rule", new { value = "Aus" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await zweiter.PostAsJsonAsync("/api/settings/author-rule/confirm", new { value = "Begruendung" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Flow.ConfirmAuthorRule(zweiter)).StatusCode);
    }

    [Fact]
    public void Ueberlange_Endung_im_Dateinamen_ergibt_keinen_Fehler()
    {
        var name = EvidenceFiles.CleanName("a." + new string('x', 300));
        Assert.True(name.Length <= EvidenceFiles.MaxName);
    }

    [Fact]
    public async Task Passwort_aendern_ist_gebremst()
    {
        using var f = new AppFactory();
        var c = f.As("bremse", "Leser");
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("/api/auth/password", new { current = "falsch-" + i, @new = "ganz-neues-passwort-42" })).StatusCode);
        Assert.Equal((HttpStatusCode)429, (await c.PostAsJsonAsync("/api/auth/password", new { current = AppFactory.Password, @new = "ganz-neues-passwort-42" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await f.As("lang", "Leser").PostAsJsonAsync("/api/auth/password", new { current = new string('x', 1001), @new = "ganz-neues-passwort-42" })).StatusCode);
    }

    [Fact]
    public async Task Eigene_Claims_von_aussen_ueberspringen_die_Pruefung_nicht()
    {
        using var d = new TempData();
        var loader = new RoleLoader(d.Db, new ConfigurationBuilder().Build(), new AuthState(AuthModes.Oidc));
        // Ein OIDC-Token (MapInboundClaims=false) mit gleichnamigen Claims und einer Rolle.
        var token = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "fremd@firma.example"), new Claim(AuthSetup.ActiveClaim, "1"),
            new Claim("rm_checked", "1"), new Claim(ClaimTypes.Role, Roles.Admin)], "oidc"));
        var p = await loader.TransformAsync(token);
        Assert.False(p.IsInRole(Roles.Admin));
        Assert.DoesNotContain(p.Identities.Where(i => i.AuthenticationType == "oidc").SelectMany(i => i.Claims), c => c.Type.StartsWith("rm_"));
        // Ein zweiter Durchgang ändert nichts mehr.
        Assert.Same(p, await loader.TransformAsync(p));
    }
}
