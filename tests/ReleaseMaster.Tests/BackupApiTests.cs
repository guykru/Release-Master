using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace ReleaseMaster.Tests;

public sealed class BackupApiTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    private const string Pw = "sicherungs-passwort";

    private static async Task<long> NewRelease(HttpClient http, string name)
    {
        var r = await http.PostAsJsonAsync("/api/releases", new { name, customer = "Bank", planned = "2026-12-15" });
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
    }

    private static async Task<string[]> ReleaseNames(HttpClient http) =>
        (await http.GetFromJsonAsync<JsonElement[]>("/api/releases"))!.Select(x => x.GetProperty("name").GetString()!).ToArray();

    private static async Task<byte[]> Download(HttpClient http, string? password)
    {
        var r = await http.PostAsJsonAsync("/api/backup/download", new { password });
        r.EnsureSuccessStatusCode();
        Assert.EndsWith(".rmbackup", r.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        return await r.Content.ReadAsByteArrayAsync();
    }

    private static async Task<HttpResponseMessage> Check(HttpClient http, byte[] file, string? password, string? code = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/backup/restore/check") { Content = new ByteArrayContent(file) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        if (password is not null) req.Headers.Add("X-Backup-Password", password);
        if (code is not null) req.Headers.Add("X-Setup-Code", code);
        return await http.SendAsync(req);
    }

    [Fact]
    public async Task Herunterladen_pruefen_und_wiederherstellen()
    {
        var admin = _app.Admin();
        await NewRelease(admin, "Gesichert");
        var file = await Download(admin, Pw);
        await NewRelease(admin, "Danach");

        var check = await Check(admin, file, Pw);
        Assert.Equal(HttpStatusCode.OK, check.StatusCode);
        var preview = await check.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, preview.GetProperty("releases").GetInt32());
        Assert.Equal(2, preview.GetProperty("currentReleases").GetInt32());
        var token = preview.GetProperty("token").GetString();

        var wrong = await admin.PostAsJsonAsync("/api/backup/restore", new { token, confirm = "ja" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal(2, (await ReleaseNames(admin)).Length);

        var ok = await admin.PostAsJsonAsync("/api/backup/restore", new { token, confirm = "WIEDERHERSTELLEN" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(["Gesichert"], await ReleaseNames(admin));
        var verify = await admin.GetFromJsonAsync<JsonElement>("/api/audit/verify");
        Assert.True(verify.GetProperty("ok").GetBoolean());

        var again = await admin.PostAsJsonAsync("/api/backup/restore", new { token, confirm = "WIEDERHERSTELLEN" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Falsches_Passwort_gibt_klare_Meldung()
    {
        var admin = _app.Admin();
        var r = await Check(admin, await Download(admin, Pw), "ein-falsches-passwort");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Passwort", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Nur_Administratoren()
    {
        var reader = _app.As("leser", "Leser");
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync("/api/backup/download", new { password = (string?)null })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/backup/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Check(reader, [1, 2, 3], null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Check(_app.CreateClient(), [1, 2, 3], null)).StatusCode);
    }

    [Fact]
    public async Task Einstellungen_geben_das_Passwort_nie_zurueck()
    {
        var admin = _app.Admin();
        var folder = Path.Combine(_app.DataDir, "ziel");
        Directory.CreateDirectory(folder);
        var r = await admin.PutAsJsonAsync("/api/backup/settings", new { enabled = true, folder, time = "03:30", keep = 7, encrypt = true, password = Pw });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var text = await admin.GetStringAsync("/api/backup/settings");
        Assert.DoesNotContain(Pw, text);
        var s = JsonDocument.Parse(text).RootElement;
        Assert.True(s.GetProperty("hasPassword").GetBoolean());
        Assert.Equal("03:30", s.GetProperty("time").GetString());

        var run = await admin.PostAsync("/api/backup/run", null);
        Assert.Equal(HttpStatusCode.OK, run.StatusCode);
        Assert.Single(Directory.GetFiles(folder, "ReleaseMaster_*.rmbackup"));
        var after = await admin.GetFromJsonAsync<JsonElement>("/api/backup/settings");
        Assert.True(after.GetProperty("runs")[0].GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Ungueltige_Einstellungen_werden_abgelehnt()
    {
        var admin = _app.Admin();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/backup/settings", new { time = "25:99" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/backup/settings", new { keep = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/backup/settings", new { folder = "relativ\\pfad" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/backup/settings", new { enabled = true, folder = _app.DataDir, encrypt = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/backup/settings", new { password = "kurz" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/backup/test-folder", new { folder = "relativ" })).StatusCode);
    }

    [Fact]
    public async Task Ersteinrichtung_kann_aus_Sicherung_uebernehmen()
    {
        byte[] file;
        using (var source = new AppFactory())
        {
            var admin = source.Admin();
            await NewRelease(admin, "Vom alten Server");
            file = await Download(admin, Pw);
        }

        var anonymous = _app.CreateClient();
        var code = File.ReadAllText(Path.Combine(_app.DataDir, "ersteinrichtung.txt")).Trim();
        Assert.Equal(HttpStatusCode.Forbidden, (await Check(anonymous, file, Pw, "FALSCH")).StatusCode);
        var check = await Check(anonymous, file, Pw, code);
        Assert.Equal(HttpStatusCode.OK, check.StatusCode);
        var token = (await check.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        var restore = new HttpRequestMessage(HttpMethod.Post, "/api/backup/restore") { Content = JsonContent.Create(new { token, confirm = "WIEDERHERSTELLEN" }) };
        restore.Headers.Add("X-Setup-Code", code);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.SendAsync(restore)).StatusCode);

        // Danach gilt das Konto vom alten Server, und die Ersteinrichtung ist geschlossen.
        var login = await anonymous.PostAsJsonAsync("/api/auth/login", new { login = "admin", password = AppFactory.Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal(["Vom alten Server"], await ReleaseNames(anonymous));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Check(_app.CreateClient(), file, Pw, code)).StatusCode);
    }
}
