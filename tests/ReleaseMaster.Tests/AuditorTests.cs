using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace ReleaseMaster.Tests;

public sealed class AuditorTests(AppFactory app) : IClassFixture<AppFactory>
{
    private HttpClient Auditor(string token)
    {
        var c = app.CreateClient();
        c.DefaultRequestHeaders.Add("X-Access-Token", token);
        return c;
    }

    private async Task<(long Id, string Token)> NewLink(string name = "K. Schmid, Revision", int days = 30, string customer = "Musterbank AG")
    {
        var r = await app.Admin().PostAsJsonAsync("/api/auditor-links", new { name, days, customer });
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        var url = body.GetProperty("url").GetString()!;
        Assert.Contains("/pruefung.html#", url);
        return (body.GetProperty("id").GetInt64(), url[(url.IndexOf('#') + 1)..]);
    }

    [Fact]
    public async Task Paket_enthaelt_Dateien_und_stimmige_Pruefsummen()
    {
        var (rid, _) = await Flow.SealedRelease(app, "Paket");
        var bytes = await app.Admin().GetByteArrayAsync($"/api/releases/{rid}/evidence");
        using var zip = new ZipArchive(new MemoryStream(bytes));
        var names = zip.Entries.Select(e => e.FullName).ToHashSet();
        foreach (var n in new[] { "release.json", "release-notes-it.html", "release-notes-fach.html", "release-notes-management.html",
                     "audit-trail.csv", "freigaben.csv", "kenntnisnahmen.csv", "verlauf.csv", "LIESMICH.txt", "SHA256SUMS.txt" })
            Assert.Contains(n, names);
        var sums = new StreamReader(zip.GetEntry("SHA256SUMS.txt")!.Open()).ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(names.Count - 1, sums.Length);
        foreach (var line in sums)
        {
            var (hash, file) = (line[..64], line[66..]);
            using var s = zip.GetEntry(file)!.Open();
            Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant());
        }
        Assert.Contains("TLS 1.3", new StreamReader(zip.GetEntry("release.json")!.Open()).ReadToEnd());
    }

    [Fact]
    public async Task Paket_ohne_Siegel_gibt_409()
    {
        var rid = await Flow.Release(app.Admin(), "Ohne Paket");
        Assert.Equal(HttpStatusCode.Conflict, (await app.Admin().GetAsync($"/api/releases/{rid}/evidence")).StatusCode);
    }

    [Fact]
    public async Task Pruefer_sieht_Releases_prueft_Kette_und_laedt_Paket()
    {
        var (rid, _) = await Flow.SealedRelease(app, "Für Prüfer");
        var (_, token) = await NewLink();
        var c = Auditor(token);
        var home = await c.GetFromJsonAsync<JsonElement>("/api/public/audit");
        Assert.Equal("K. Schmid, Revision", home.GetProperty("name").GetString());
        Assert.Contains(home.GetProperty("releases").EnumerateArray(), r => r.GetProperty("id").GetInt64() == rid);
        var v = await c.GetFromJsonAsync<JsonElement>("/api/public/audit/verify");
        Assert.True(v.GetProperty("audit").GetProperty("ok").GetBoolean());
        Assert.All(v.GetProperty("seals").EnumerateArray(), s => Assert.True(s.GetProperty("ok").GetBoolean()));
        var zip = await c.GetAsync($"/api/public/audit/releases/{rid}/evidence");
        Assert.Equal("application/zip", zip.Content.Headers.ContentType!.MediaType);
        Assert.False((await c.PostAsJsonAsync($"/api/public/audit/releases/{rid}/evidence", new { })).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/releases")).StatusCode);
    }

    [Fact]
    public async Task Pruefer_Zugriff_steht_im_Audit()
    {
        var (_, token) = await NewLink("Audit-Person");
        await Auditor(token).GetAsync("/api/public/audit");
        Assert.Contains("Prüfer Audit-Person", await app.Admin().GetStringAsync("/api/audit"));
    }

    [Fact]
    public async Task Abgelaufener_Link_401()
    {
        var (id, token) = await NewLink("Abgelaufen");
        app.Sql($"UPDATE auditor_links SET expires='2020-01-01T00:00:00.0000000Z' WHERE id={id}");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Auditor(token).GetAsync("/api/public/audit")).StatusCode);
    }

    [Fact]
    public async Task Widerrufener_Link_401()
    {
        var (id, token) = await NewLink("Widerrufen");
        (await app.Admin().DeleteAsync($"/api/auditor-links/{id}")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Auditor(token).GetAsync("/api/public/audit")).StatusCode);
        var list = await app.Admin().GetFromJsonAsync<JsonElement[]>("/api/auditor-links");
        Assert.False(list.Single(l => l.GetProperty("id").GetInt64() == id).GetProperty("active").GetBoolean());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(91)]
    public async Task Laufzeit_ausserhalb_1_bis_90_Tage_abgelehnt(int days) =>
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Admin().PostAsJsonAsync("/api/auditor-links", new { name = "X", days, customer = "Musterbank AG" })).StatusCode);

    [Fact]
    public async Task Nur_Admin_legt_Pruefer_Links_an() =>
        Assert.Equal(HttpStatusCode.Forbidden, (await app.As("pl-autor", "Autor").PostAsJsonAsync("/api/auditor-links", new { name = "X", days = 5, customer = "Musterbank AG" })).StatusCode);

    [Fact]
    public async Task Pruefer_Link_braucht_bekannten_Kunden()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Admin().PostAsJsonAsync("/api/auditor-links", new { name = "X", days = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Admin().PostAsJsonAsync("/api/auditor-links", new { name = "X", days = 5, customer = "Gibt es nicht AG" })).StatusCode);
    }

    [Fact]
    public async Task Pruefer_sieht_nur_seinen_Kunden()
    {
        var (mine, _) = await Flow.SealedRelease(app, "Eigene Bank Release");
        var admin = app.Admin();
        var other = await Flow.Release(admin, "Geheimprojekt Andere Bank", customer: "Andere Bank AG");
        var eid = await Flow.Entry(admin, other);
        (await admin.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" })).EnsureSuccessStatusCode();
        var approver = app.As("freigeber", "Prüfer", "Freigeber");
        (await approver.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben" })).EnsureSuccessStatusCode();
        (await approver.PostAsync($"/api/releases/{other}/approve", null)).EnsureSuccessStatusCode();

        var c = Auditor((await NewLink("Revision Musterbank")).Token);
        var home = await c.GetFromJsonAsync<JsonElement>("/api/public/audit");
        Assert.Equal("Musterbank AG", home.GetProperty("customer").GetString());
        Assert.All(home.GetProperty("releases").EnumerateArray(), r => Assert.Equal("Musterbank AG", r.GetProperty("customer").GetString()));
        Assert.DoesNotContain(home.GetProperty("releases").EnumerateArray(), r => r.GetProperty("id").GetInt64() == other);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/api/public/audit/releases/{other}/evidence")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/api/public/audit/releases/{other}/at?ts=2030-01-01T00:00:00Z")).StatusCode);
        var v = await c.GetFromJsonAsync<JsonElement>("/api/public/audit/verify");
        var otherSeal = app.ScalarLong($"SELECT MAX(id) FROM seals WHERE release_id={other}");
        Assert.DoesNotContain(v.GetProperty("seals").EnumerateArray(), x => x.GetProperty("id").GetInt64() == otherSeal);
        Assert.NotEmpty(v.GetProperty("seals").EnumerateArray());

        using var zip = new ZipArchive(new MemoryStream(await c.GetByteArrayAsync($"/api/public/audit/releases/{mine}/evidence")));
        var csv = new StreamReader(zip.GetEntry("audit-trail.csv")!.Open()).ReadToEnd();
        Assert.Contains($"Release #{mine}", csv);
        Assert.DoesNotContain("Andere Bank", csv);
        Assert.DoesNotContain($"Release #{other}", csv);
        Assert.Contains("vorheriger_pruefwert", csv.Split('\n')[0]);
    }

    [Fact]
    public async Task Zeitreise_zeigt_alten_Titel()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Zeitreise");
        var eid = await Flow.Entry(admin, rid, Flow.Complete("Alter Titel"));
        app.Sql($"UPDATE entry_history SET ts='2026-12-01T08:00:00.0000000Z' WHERE entry_id={eid}");
        var e = await admin.GetFromJsonAsync<JsonElement>($"/api/entries/{eid}");
        var body = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(Flow.Complete("Neuer Titel")))!;
        body["rev"] = e.GetProperty("rev").GetInt64();
        (await admin.PutAsJsonAsync($"/api/entries/{eid}", body)).EnsureSuccessStatusCode();

        var then = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/at?ts=2026-12-02T00:00:00Z");
        Assert.Equal("Alter Titel", then.GetProperty("entries")[0].GetProperty("title").GetString());
        var now = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/at?ts=2099-01-01T00:00:00Z");
        Assert.Equal("Neuer Titel", now.GetProperty("entries")[0].GetProperty("title").GetString());
        var before = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/at?ts=2026-11-01T00:00:00Z");
        Assert.Equal(0, before.GetProperty("entries").GetArrayLength());
        Assert.True(now.GetProperty("marks").GetArrayLength() >= 2);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"/api/releases/{rid}/at?ts=gestern")).StatusCode);
    }

    [Fact]
    public async Task Pruefer_sieht_keine_Entwuerfe_nach_der_letzten_versiegelten_Fassung()
    {
        var (rid, _) = await Flow.SealedRelease(app, "Nach dem Siegel geändert");
        var admin = app.Admin();
        await Flow.Entry(admin, rid, Flow.Complete("Geheimer Entwurf nach dem Siegel"));
        var (_, token) = await NewLink();
        var c = Auditor(token);
        var seen = await c.GetStringAsync($"/api/public/audit/releases/{rid}/at?ts=2099-01-01T00:00:00Z");
        Assert.DoesNotContain("Geheimer Entwurf", seen);
        // Intern bleibt der ganze Verlauf sichtbar.
        Assert.Contains("Geheimer Entwurf", await admin.GetStringAsync($"/api/releases/{rid}/at?ts=2099-01-01T00:00:00Z"));
        using var zip = new System.IO.Compression.ZipArchive(await c.GetStreamAsync($"/api/public/audit/releases/{rid}/evidence"));
        using var verlauf = new StreamReader(zip.GetEntry("verlauf.csv")!.Open());
        Assert.DoesNotContain("Geheimer Entwurf", verlauf.ReadToEnd());
    }
}
