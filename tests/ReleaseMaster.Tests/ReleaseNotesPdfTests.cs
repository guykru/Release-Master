using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Fertige Release Notes: PDF jederzeit herunterladbar, Entwurf mit Wasserzeichen, Fassungen pro Zielgruppe.</summary>
public sealed class ReleaseNotesPdfTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static string? FileName(HttpResponseMessage r) => r.Content.Headers.ContentDisposition?.FileNameStar ?? r.Content.Headers.ContentDisposition?.FileName;

    [Fact]
    public async Task Pdf_ist_vor_und_nach_dem_Veroeffentlichen_herunterladbar()
    {
        var admin = app.Admin();
        var autor = app.As("notes-autor", "Autor");
        var leser = app.As("notes-leser", "Leser");
        var rid = await Flow.Id(await autor.PostAsJsonAsync("/api/releases", new { name = "Portal 2027.01", customer = "Musterbank AG", planned = "2027-01-12" }));
        await Flow.Id(await autor.PostAsJsonAsync($"/api/releases/{rid}/entries", new { category = "Breaking Change", title = "Neu anmelden", description = "Sitzungen enden.", textBusiness = "Bitte einmal neu anmelden." }));
        await Flow.Id(await autor.PostAsJsonAsync($"/api/releases/{rid}/entries", new { category = "Neu", title = "Passkey", description = "WebAuthn." }));

        // Vor dem Veröffentlichen: Entwurf, auch für Leser.
        var draft = await leser.GetAsync($"/api/releases/{rid}/pdf");
        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        Assert.Equal("application/pdf", draft.Content.Headers.ContentType!.MediaType);
        Assert.Contains("Entwurf", FileName(draft));
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(await draft.Content.ReadAsByteArrayAsync(), 0, 4));
        var n = await leser.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/notes");
        Assert.True(n.GetProperty("draft").GetBoolean());
        Assert.Equal(2, n.GetProperty("entries").GetArrayLength());
        Assert.Equal("Bitte einmal neu anmelden.", n.GetProperty("entries")[0].GetProperty("fach").GetString());
        Assert.Equal("WebAuthn.", n.GetProperty("entries")[1].GetProperty("fach").GetString());

        // Veröffentlicht (einfacher Modus): die versiegelte Fassung, ohne Wasserzeichen.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/settings/workflow", new { value = "Einfach" })).StatusCode);
        var pub = await autor.PostAsync($"/api/releases/{rid}/publish", null);
        Assert.Equal(HttpStatusCode.OK, pub.StatusCode);
        var sid = (await pub.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        var final = await leser.GetAsync($"/api/releases/{rid}/pdf");
        Assert.Equal(HttpStatusCode.OK, final.StatusCode);
        Assert.DoesNotContain("Entwurf", FileName(final));
        n = await leser.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/notes");
        Assert.False(n.GetProperty("draft").GetBoolean());
        Assert.Equal(sid, n.GetProperty("sealId").GetInt64());

        // Fassung pro Zielgruppe, auch im Archiv; Unbekanntes fällt auf die vollständige Fassung zurück.
        Assert.Contains("-fach", FileName(await leser.GetAsync($"/api/releases/{rid}/pdf?fassung=fach")));
        Assert.Contains("-mgmt", FileName(await leser.GetAsync($"/api/archive/{sid}/pdf?fassung=mgmt")));
        Assert.DoesNotContain("-x", FileName(await leser.GetAsync($"/api/archive/{sid}/pdf?fassung=x")));
        Assert.Equal(HttpStatusCode.NotFound, (await leser.GetAsync("/api/releases/999999/pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await leser.GetAsync("/api/releases/999999/notes")).StatusCode);
        await admin.PutAsJsonAsync("/api/settings/workflow", new { value = "Voll" });
    }

    [Fact]
    public void Fassungen_waehlen_Texte_und_Eintraege()
    {
        SealedEntry E(string cat, string risk, string biz = "", string mgmt = "") =>
            new("CHG-1", cat, "T", "Beschreibung", biz, "", "", "", "", "", "", "", risk, mgmt);
        var r = new SealedRelease(1, "R", "K", "v1.0", "2027-01-12", "frei", ["a"], DateTime.UtcNow.ToString("o"),
            [E("Neu", "Niedrig"), E("Breaking Change", "Niedrig", "Fach"), E("Fehlerbehebung", "Hoch", "", "Mgmt")]);
        Assert.Equal(["Breaking Change", "Fehlerbehebung"], PdfArchive.EntriesFor(r, "mgmt").Select(e => e.Category));
        Assert.Equal(3, PdfArchive.EntriesFor(r, "fach").Count());
        Assert.Equal("Fach", PdfArchive.TextFor(r.Entries[1], "fach"));
        Assert.Equal("Fach", PdfArchive.TextFor(r.Entries[1], "mgmt"));
        Assert.Equal("Mgmt", PdfArchive.TextFor(r.Entries[2], "mgmt"));
        Assert.Equal("Beschreibung", PdfArchive.TextFor(r.Entries[0], "fach"));
        Assert.Equal("voll", PdfArchive.NormAudience("unbekannt"));
        foreach (var a in PdfArchive.Audiences)
            foreach (var d in new[] { false, true })
                Assert.True(PdfArchive.Render(r, "ABC", a, d).Length > 1000);
    }
}
