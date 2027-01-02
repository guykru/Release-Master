using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

public sealed class DistributionTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static HttpClient Public(AppFactory app, string token)
    {
        var c = app.CreateClient();
        c.DefaultRequestHeaders.Add("X-Access-Token", token);
        return c;
    }

    private static string TokenFrom(string url) => url[(url.IndexOf('#') + 1)..];

    private async Task<(long Rid, Dictionary<string, string> Links)> Sent(string name)
    {
        var (rid, _) = await Flow.SealedRelease(app, name);
        var admin = app.Admin();
        foreach (var (n, a) in new[] { ("IT Person", "it"), ("Fach Person", "fach"), ("Chefin", "mgmt") })
            await Flow.Id(await admin.PostAsJsonAsync($"/api/releases/{rid}/recipients", new { name = n, email = n.Replace(" ", ".") + "@bank.example", audience = a }));
        var r = await admin.PostAsync($"/api/releases/{rid}/send", null);
        r.EnsureSuccessStatusCode();
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        var links = body.GetProperty("links").EnumerateArray().ToDictionary(l => l.GetProperty("name").GetString()!, l => l.GetProperty("url").GetString()!);
        return (rid, links);
    }

    [Fact]
    public async Task Neue_Fassung_wird_neu_verteilt_und_alte_Bestaetigung_zaehlt_nicht()
    {
        var (rid, links) = await Sent("Neue Fassung");
        (await Public(app, TokenFrom(links["IT Person"])).PostAsync("/api/public/recipient/ack", null)).EnsureSuccessStatusCode();
        var admin = app.Admin();
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/planned", new { planned = "2026-12-17" })).EnsureSuccessStatusCode();
        var c = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/cockpit");
        Assert.Equal(0, c.GetProperty("acked").GetInt32());
        (await app.As("freigeber", "Prüfer", "Freigeber").PostAsync($"/api/releases/{rid}/approve", null)).EnsureSuccessStatusCode();
        var again = await (await admin.PostAsync($"/api/releases/{rid}/send", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, again.GetProperty("sent").GetInt32());
        var it = await Public(app, TokenFrom(again.GetProperty("links").EnumerateArray().First(l => l.GetProperty("name").GetString() == "IT Person").GetProperty("url").GetString()!))
            .GetFromJsonAsync<JsonElement>("/api/public/recipient");
        Assert.Equal("", it.GetProperty("ackAt").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Public(app, TokenFrom(links["IT Person"])).GetAsync("/api/public/recipient")).StatusCode);
    }

    [Fact]
    public async Task Csv_im_Nachweis_entschaerft_Formeln()
    {
        var (rid, links) = await Sent("Formel");
        (await Public(app, TokenFrom(links["Fach Person"])).PostAsJsonAsync("/api/public/recipient/question", new { text = "=HYPERLINK(\"http://x\")" })).EnsureSuccessStatusCode();
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(await app.Admin().GetByteArrayAsync($"/api/releases/{rid}/evidence")));
        var csv = new StreamReader(zip.GetEntry("kenntnisnahmen.csv")!.Open()).ReadToEnd();
        Assert.Contains("'=HYPERLINK", csv);
        Assert.DoesNotContain(";=HYPERLINK", csv);
        Assert.DoesNotContain(";\"=HYPERLINK", csv);
    }

    [Fact]
    public void Token_wird_nur_als_Hash_gespeichert()
    {
        var (token, hash) = Tokens.New();
        Assert.True(token.Length >= 43);
        Assert.Equal(64, hash.Length);
        Assert.Equal(hash, Tokens.Hash(token));
        Assert.NotEqual(Tokens.New().Token, token);
    }

    [Fact]
    public async Task Senden_ohne_Siegel_gibt_409()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Ohne Siegel");
        await Flow.Id(await admin.PostAsJsonAsync($"/api/releases/{rid}/recipients", new { name = "A", email = "a@bank.example", audience = "it" }));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/releases/{rid}/send", null)).StatusCode);
    }

    [Fact]
    public async Task Empfaenger_mit_falschen_Angaben_wird_abgelehnt()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Falsch");
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/releases/{rid}/recipients", new { name = "A", email = "kein-mail", audience = "it" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/releases/{rid}/recipients", new { name = "A", email = "a@b.ch", audience = "alle" })).StatusCode);
    }

    [Fact]
    public async Task Empfaenger_sieht_nur_seine_Zielgruppe()
    {
        var (_, links) = await Sent("Zielgruppe");
        Assert.StartsWith("http", links["Fach Person"]);
        Assert.Contains("/empfang.html#", links["Fach Person"]);
        var fach = await Public(app, TokenFrom(links["Fach Person"])).GetFromJsonAsync<JsonElement>("/api/public/recipient");
        Assert.Equal("fach", fach.GetProperty("audience").GetString());
        var item = fach.GetProperty("items")[0];
        Assert.Equal("Sicherere Verbindungen.", item.GetProperty("text").GetString());
        Assert.DoesNotContain("TLS 1.2 wird abgelehnt", fach.GetRawText());
        var it = await Public(app, TokenFrom(links["IT Person"])).GetFromJsonAsync<JsonElement>("/api/public/recipient");
        Assert.Contains("TLS 1.2 wird abgelehnt", it.GetRawText());
        var mgmt = await Public(app, TokenFrom(links["Chefin"])).GetFromJsonAsync<JsonElement>("/api/public/recipient");
        Assert.Equal("Sicherheit auf aktuellem Stand.", mgmt.GetProperty("items")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task Bestaetigung_wird_gespeichert_und_auditiert()
    {
        var (rid, links) = await Sent("Bestätigung");
        var c = Public(app, TokenFrom(links["Fach Person"]));
        (await c.PostAsync("/api/public/recipient/ack", null)).EnsureSuccessStatusCode();
        (await c.PostAsJsonAsync("/api/public/recipient/question", new { text = "Betrifft das SWIFT?" })).EnsureSuccessStatusCode();
        var list = await app.Admin().GetFromJsonAsync<JsonElement[]>($"/api/releases/{rid}/recipients");
        var p = list.Single(x => x.GetProperty("name").GetString() == "Fach Person");
        Assert.NotEqual("", p.GetProperty("ackAt").GetString());
        Assert.NotEqual("", p.GetProperty("openedAt").GetString());
        Assert.Equal("Betrifft das SWIFT?", p.GetProperty("question").GetString());
        Assert.Contains("Kenntnisnahme", await app.Admin().GetStringAsync("/api/audit"));
        var cockpit = await app.Admin().GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/cockpit");
        Assert.Equal("Go-Live", cockpit.GetProperty("stage").GetString());
        Assert.Equal(1, cockpit.GetProperty("acked").GetInt32());
    }

    [Fact]
    public async Task Alter_Link_nach_Erinnern_ungueltig()
    {
        var (rid, links) = await Sent("Erinnern");
        var old = TokenFrom(links["IT Person"]);
        // Gleich nach dem Verteilen erinnert die App niemanden (Doppelklick): Der neue Link machte den eben verschickten ungültig.
        var early = await (await app.Admin().PostAsync($"/api/releases/{rid}/remind", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, early.GetProperty("links").GetArrayLength());
        Assert.Equal(HttpStatusCode.OK, (await Public(app, old).GetAsync("/api/public/recipient")).StatusCode);
        app.OpenDb().Write(tx => { tx.Exec("UPDATE recipients SET token_at=$a WHERE release_id=$b", ReleaseMaster.AppClock.UtcNow.AddMinutes(-5).ToString("o"), rid); return 0; });
        var r = await app.Admin().PostAsync($"/api/releases/{rid}/remind", null);
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, body.GetProperty("links").GetArrayLength());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Public(app, old).GetAsync("/api/public/recipient")).StatusCode);
        var fresh = body.GetProperty("links").EnumerateArray().Single(l => l.GetProperty("name").GetString() == "IT Person").GetProperty("url").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await Public(app, TokenFrom(fresh)).GetAsync("/api/public/recipient")).StatusCode);
    }

    [Fact]
    public async Task Mail_wird_in_Ablageordner_geschrieben()
    {
        var dir = Path.Combine(app.DataDir, "mail-out");
        Directory.CreateDirectory(dir);
        var admin = app.Admin();
        (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Mail:PickupDirectory"] = dir, ["Mail:From"] = "release@dienstleister.example" })).EnsureSuccessStatusCode();
        try
        {
            var (rid, _) = await Flow.SealedRelease(app, "Mail");
            await Flow.Id(await admin.PostAsJsonAsync($"/api/releases/{rid}/recipients", new { name = "Mail Person", email = "mail@bank.example", audience = "fach" }));
            var body = await (await admin.PostAsync($"/api/releases/{rid}/send", null)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(1, body.GetProperty("mailed").GetInt32());
            Assert.Equal(0, body.GetProperty("links").GetArrayLength());
            var eml = File.ReadAllText(Directory.GetFiles(dir, "*.eml").Single());
            Assert.Contains("mail@bank.example", eml);
        }
        finally
        {
            (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Mail:PickupDirectory"] = "" })).EnsureSuccessStatusCode();
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("falsch")]
    public async Task Oeffentliche_Route_ohne_gueltigen_Token_401(string token)
    {
        app.Admin();
        var c = token.Length > 0 ? Public(app, token) : app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/public/recipient")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsync("/api/public/recipient/ack", null)).StatusCode);
    }

    [Fact]
    public async Task Leser_darf_nicht_verteilen()
    {
        var (rid, _) = await Flow.SealedRelease(app, "Leser verteilt");
        Assert.Equal(HttpStatusCode.Forbidden, (await app.As("vt-leser", "Leser").PostAsync($"/api/releases/{rid}/send", null)).StatusCode);
    }
}

public sealed class PreviewTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Vorschau_zeigt_versiegelte_Fassung_je_Zielgruppe()
    {
        var (rid, _) = await Flow.SealedRelease(app, "Vorschau");
        var p = await app.Admin().GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/preview?audience=fach");
        Assert.Equal("Sicherere Verbindungen.", p.GetProperty("items")[0].GetProperty("text").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Admin().GetAsync($"/api/releases/{rid}/preview?audience=x")).StatusCode);
        var none = await Flow.Release(app.Admin(), "Ohne Vorschau");
        Assert.Equal(HttpStatusCode.NotFound, (await app.Admin().GetAsync($"/api/releases/{none}/preview?audience=it")).StatusCode);
    }
}

public sealed class MailFailureTests(AppFactory app) : IClassFixture<AppFactory>
{
    private async Task<long> WithRecipients(string name)
    {
        var (rid, _) = await Flow.SealedRelease(app, name);
        foreach (var n in new[] { "Eins", "Zwei" })
            await Flow.Id(await app.Admin().PostAsJsonAsync($"/api/releases/{rid}/recipients", new { name = n, email = n + "@bank.example", audience = "it" }));
        return rid;
    }

    [Fact]
    public async Task Mailfehler_laesst_Empfaenger_unverteilt_und_meldet_502()
    {
        var rid = await WithRecipients("Mailfehler");
        (await app.Admin().PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Mail:From"] = "rm@firma.example", ["Mail:PickupDirectory"] = "/gibt/es/nicht/rm" })).EnsureSuccessStatusCode();
        var r = await app.Admin().PostAsync($"/api/releases/{rid}/send", null);
        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
        Assert.Equal(2, app.ScalarLong($"SELECT COUNT(*) FROM recipients WHERE release_id={rid} AND sent_at=''"));

        (await app.Admin().PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Mail:From"] = "kein absender", ["Mail:PickupDirectory"] = Path.GetTempPath() })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadGateway, (await app.Admin().PostAsync($"/api/releases/{rid}/send", null)).StatusCode);
        Assert.Equal(2, app.ScalarLong($"SELECT COUNT(*) FROM recipients WHERE release_id={rid} AND sent_at=''"));
    }
}
