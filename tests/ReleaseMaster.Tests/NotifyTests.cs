using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Benachrichtigungen per E-Mail und Teams (Optimierung 5).</summary>
public sealed class NotifyTests(AppFactory app) : IClassFixture<AppFactory>
{
    private async Task<string> MailDir(string name)
    {
        var dir = Path.Combine(app.DataDir, "notify-" + name);
        Directory.CreateDirectory(dir);
        (await app.Admin().PutAsJsonAsync("/api/settings", new Dictionary<string, string>
            { ["Mail:PickupDirectory"] = dir, ["Mail:From"] = "release@dienstleister.example" })).EnsureSuccessStatusCode();
        return dir;
    }

    private async Task Set(string key, string value) =>
        (await app.Admin().PutAsJsonAsync("/api/settings", new Dictionary<string, string> { [key] = value })).EnsureSuccessStatusCode();

    private static async Task<long> Id(HttpResponseMessage r)
    {
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
    }

    [Theory]
    [InlineData(Notify.ReviewMail, "vielleicht")]
    [InlineData(Notify.Digest, "ja")]
    [InlineData(Notify.DigestTime, "7 Uhr")]
    [InlineData(Notify.DigestTime, "25:00")]
    [InlineData(Notify.Teams, "http://teams.example/hook")]
    [InlineData(Notify.Teams, "https://user:pw@teams.example/hook")]
    public async Task Ungueltige_Einstellungen_werden_abgelehnt(string key, string value)
    {
        var r = await app.Admin().PutAsJsonAsync("/api/settings", new Dictionary<string, string> { [key] = value });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task Lange_Teams_Adresse_wird_angenommen()
    {
        await Set(Notify.Teams, "https://prod-12.westeurope.logic.azure.com:443/workflows/" + new string('a', 32) + "/triggers/manual/paths/invoke?api-version=2016-06-01&sp=%2Ftriggers%2Fmanual%2Frun&sv=1.0&sig=" + new string('b', 43));
        await Set(Notify.Teams, "");
    }

    [Fact]
    public async Task Pruefer_bekommen_eine_Mail_wenn_ein_Eintrag_zur_Pruefung_kommt()
    {
        var dir = await MailDir("pruefung");
        var admin = app.Admin();
        app.As("mail-pruefer", "Prüfer");
        app.As("mail-leser", "Leser");
        app.Sql("UPDATE users SET email='pruefer@bank.example' WHERE login='mail-pruefer'");
        app.Sql("UPDATE users SET email='leser@bank.example' WHERE login='mail-leser'");
        app.Sql("UPDATE users SET email='admin@bank.example' WHERE login='admin'");
        await Set(Notify.ReviewMail, "an");
        try
        {
            var rid = await Id(await admin.PostAsJsonAsync("/api/releases", new { name = "Hinweis Release", customer = "Hinweis Bank", planned = "2027-01-20" }));
            var eid = await Id(await admin.PostAsJsonAsync($"/api/releases/{rid}/entries", new { category = "Neu", title = "Neue Kontoübersicht" }));
            (await admin.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" })).EnsureSuccessStatusCode();

            string[] files = [];
            for (var i = 0; i < 50 && files.Length == 0; i++) { await Task.Delay(100); files = Directory.GetFiles(dir, "*.eml"); }
            var mail = Assert.Single(files);
            // Die Datei entsteht, bevor ihr Inhalt geschrieben ist: warten, bis die Mail ganz da ist.
            var raw = "";
            for (var i = 0; i < 50 && raw.Length == 0; i++)
            {
                try { raw = File.ReadAllText(mail); } catch (IOException) { }
                if (raw.Length == 0) await Task.Delay(100);
            }
            var eml = raw + PasswordResetTests.Decode(raw);
            Assert.Contains("pruefer@bank.example", eml);
            Assert.Contains($"/#/eintrag/{eid}", eml);
            // Weder Leser noch wer selbst verschoben und geschrieben hat.
            Assert.DoesNotContain("leser@bank.example", eml);
            Assert.DoesNotContain("admin@bank.example", eml);
        }
        finally
        {
            await Set(Notify.ReviewMail, "aus");
            await Set("Mail:PickupDirectory", "");
        }
    }

    [Fact]
    public async Task Ausgeschaltet_geht_keine_Mail()
    {
        var dir = await MailDir("aus");
        var admin = app.Admin();
        app.As("mail-pruefer2", "Prüfer");
        app.Sql("UPDATE users SET email='pruefer2@bank.example' WHERE login='mail-pruefer2'");
        try
        {
            var rid = await Id(await admin.PostAsJsonAsync("/api/releases", new { name = "Still Release", customer = "Hinweis Bank", planned = "2027-01-21" }));
            var eid = await Id(await admin.PostAsJsonAsync($"/api/releases/{rid}/entries", new { category = "Neu", title = "Still" }));
            (await admin.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" })).EnsureSuccessStatusCode();
            await Task.Delay(500);
            Assert.Empty(Directory.GetFiles(dir, "*.eml"));
        }
        finally { await Set("Mail:PickupDirectory", ""); }
    }

    [Fact]
    public async Task Tageszusammenfassung_einmal_pro_Werktag_ab_der_Uhrzeit()
    {
        var dir = await MailDir("digest");
        var admin = app.Admin();
        app.Sql("UPDATE users SET email='admin@bank.example' WHERE login='admin'");
        var rid = await Id(await admin.PostAsJsonAsync("/api/releases", new { name = "Zusammenfassung Release", customer = "Hinweis Bank", planned = "2027-01-22" }));
        await Id(await admin.PostAsJsonAsync($"/api/releases/{rid}/entries", new { category = "Neu", title = "Offener Eintrag" }));
        await Set(Notify.Digest, "an");
        await Set(Notify.DigestTime, "07:30");
        var n = app.Services.GetRequiredService<Notifier>();
        try
        {
            Assert.Equal(0, await n.DigestIfDue(new DateTime(2026, 12, 19, 9, 0, 0)));   // Samstag
            Assert.Equal(0, await n.DigestIfDue(new DateTime(2026, 12, 21, 7, 0, 0)));   // Montag, zu früh
            Assert.True(await n.DigestIfDue(new DateTime(2026, 12, 21, 7, 45, 0)) >= 1); // Montag, fällig
            Assert.Equal(0, await n.DigestIfDue(new DateTime(2026, 12, 21, 12, 0, 0)));  // am selben Tag nicht nochmals
            var eml = string.Join("\n", Directory.GetFiles(dir, "*.eml").Select(File.ReadAllText).Select(t => t + PasswordResetTests.Decode(t)));
            Assert.Contains("admin@bank.example", eml);
            Assert.Contains("Offener Eintrag", eml);
        }
        finally
        {
            await Set(Notify.Digest, "aus");
            await Set("Mail:PickupDirectory", "");
        }
    }

    [Fact]
    public void Ohne_offene_Aufgaben_keine_Zusammenfassung()
    {
        Assert.Null(Notify.DigestText("Anna", [], "https://rm.example"));
        var m = Notify.DigestText("Anna", [new("pruefen", 1, "Kernbank", 7, "Login neu", "Wartet auf eine zweite Person.", "#/eintrag/7")], "https://rm.example");
        Assert.NotNull(m);
        Assert.Contains("https://rm.example/#/eintrag/7", m.Value.Body);
        Assert.Contains("1 Sache", m.Value.Subject);
    }

    [Fact]
    public void Teams_Nachricht_ist_eine_Adaptive_Card()
    {
        var json = JsonSerializer.Serialize(Notify.TeamsCard("Titel", "Text", "https://rm.example/#/eintrag/1"));
        var doc = JsonDocument.Parse(json).RootElement;
        Assert.Equal("message", doc.GetProperty("type").GetString());
        var card = doc.GetProperty("attachments")[0];
        Assert.Equal("application/vnd.microsoft.card.adaptive", card.GetProperty("contentType").GetString());
        Assert.Equal("AdaptiveCard", card.GetProperty("content").GetProperty("type").GetString());
        Assert.Equal("Action.OpenUrl", card.GetProperty("content").GetProperty("actions")[0].GetProperty("type").GetString());
    }

    [Fact]
    public async Task Teams_Probe_ohne_Adresse_sagt_was_fehlt()
    {
        var r = await app.Admin().PostAsync("/api/notify/teams-test", null);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }
}
