using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ReleaseMaster.Update;

namespace ReleaseMaster.Tests;

public sealed class UpdateApiTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Status_zeigt_Version_und_Einstellungen()
    {
        var s = await _app.Admin().GetFromJsonAsync<JsonElement>("/api/update/status");
        Assert.False(string.IsNullOrEmpty(s.GetProperty("installed").GetString()));
        Assert.True(s.GetProperty("settings").GetProperty("check").GetBoolean());
        Assert.False(s.GetProperty("settings").GetProperty("autoInstall").GetBoolean());
        Assert.Equal("03:00", s.GetProperty("settings").GetProperty("time").GetString());
        Assert.Equal("guykru/Release-Master", s.GetProperty("settings").GetProperty("repository").GetString());
        Assert.Equal(JsonValueKind.Null, s.GetProperty("pending").ValueKind);
    }

    [Fact]
    public async Task Nur_Administratoren()
    {
        var author = _app.As("autor", "Autor");
        Assert.Equal(HttpStatusCode.Forbidden, (await author.GetAsync("/api/update/status")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await author.PostAsync("/api/update/install", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await author.PostAsync("/api/update/upload", new ByteArrayContent([1]))).StatusCode);
    }

    [Theory]
    [InlineData("{\"time\":\"25:00\"}", "Uhrzeit")]
    [InlineData("{\"repository\":\"https://evil.example/x\"}", "Quelle")]
    [InlineData("{\"proxy\":\"ftp://proxy\"}", "Proxy")]
    [InlineData("{\"token\":\"kein token\"}", "GitHub-Token")]
    public async Task Ungueltige_Einstellungen_werden_abgelehnt(string body, string expected)
    {
        var r = await _app.Admin().PutAsync("/api/update/settings", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains(expected, await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Einstellungen_werden_gespeichert_und_protokolliert()
    {
        var admin = _app.Admin();
        var r = await admin.PutAsJsonAsync("/api/update/settings", new { check = false, autoInstall = true, time = "04:30", proxy = "http://proxy.bank.local:8080" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var s = (await admin.GetFromJsonAsync<JsonElement>("/api/update/status")).GetProperty("settings");
        Assert.False(s.GetProperty("check").GetBoolean());
        Assert.True(s.GetProperty("autoInstall").GetBoolean());
        Assert.Equal("04:30", s.GetProperty("time").GetString());
        var audit = await admin.GetFromJsonAsync<JsonElement[]>("/api/audit");
        Assert.Contains(audit!, a => a.GetProperty("action").GetString() == "Updates eingerichtet");
    }

    [Fact]
    public async Task Installation_ohne_gefundene_Version_wird_abgelehnt()
    {
        var r = await _app.Admin().PostAsync("/api/update/install", null);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task Upload_ohne_Signatur_wird_abgelehnt()
    {
        var r = await _app.Admin().PostAsync("/api/update/upload", new ByteArrayContent([1, 2, 3]));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Signaturdatei", await r.Content.ReadAsStringAsync());
    }
    [Fact]
    public async Task Lese_Token_wird_gesetzt_nie_angezeigt_und_wieder_entfernt()
    {
        const string token = "github_pat_11ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        var admin = _app.Admin();
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/update/settings", new { token })).StatusCode);
        var raw = await admin.GetStringAsync("/api/update/status");
        Assert.DoesNotContain(token, raw);
        Assert.True(JsonDocument.Parse(raw).RootElement.GetProperty("settings").GetProperty("hasToken").GetBoolean());
        Assert.DoesNotContain(token, await admin.GetStringAsync("/api/audit"));

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/update/settings", new { removeToken = true })).StatusCode);
        var s = (await admin.GetFromJsonAsync<JsonElement>("/api/update/status")).GetProperty("settings");
        Assert.False(s.GetProperty("hasToken").GetBoolean());
    }
}

public sealed class UpdateSchedulerTests
{
    private static UpdateSettings S(bool check = true, bool auto = true) => new(check, auto, new TimeOnly(3, 0), "a/b", "");

    [Fact]
    public void Suche_einmal_am_Tag()
    {
        var now = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(UpdateScheduler.CheckDue(S(), now, null));
        Assert.False(UpdateScheduler.CheckDue(S(), now, now.AddHours(-23)));
        Assert.True(UpdateScheduler.CheckDue(S(), now, now.AddHours(-24)));
        Assert.False(UpdateScheduler.CheckDue(S(check: false), now, null));
    }

    [Fact]
    public void Automatische_Installation_nur_nachts_und_einmal()
    {
        var night = new DateTime(2026, 12, 8, 3, 5, 0);
        Assert.True(UpdateScheduler.InstallDue(S(), night, null, available: true, pending: false));
        Assert.False(UpdateScheduler.InstallDue(S(), night.AddHours(-1), null, true, false));
        Assert.False(UpdateScheduler.InstallDue(S(), night, night.AddMinutes(-2), true, false));
        Assert.True(UpdateScheduler.InstallDue(S(), night, night.AddDays(-1), true, false));
        Assert.False(UpdateScheduler.InstallDue(S(), night, null, available: false, pending: false));
        Assert.False(UpdateScheduler.InstallDue(S(), night, null, true, pending: true));
        Assert.False(UpdateScheduler.InstallDue(S(auto: false), night, null, true, false));
    }
}

public sealed class SignUpdateCommandTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rm-sign-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void Signiert_mit_Schluessel_aus_der_Umgebung()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var file = Path.Combine(_dir, "ReleaseMaster-1.2.3.msi");
        File.WriteAllText(file, "msi");
        var output = new StringWriter();
        Assert.Equal(0, SignUpdateCommand.Run(["sign-update", file, "v1.2.3"], key.ExportECPrivateKeyPem(), output));
        var info = UpdateSignature.Verify(file, File.ReadAllText(file + ".sig"), [key.ExportSubjectPublicKeyInfoPem()]);
        Assert.Equal("1.2.3", info.Version);
    }

    [Fact]
    public void Ohne_Schluessel_Fehler()
    {
        var file = Path.Combine(_dir, "ReleaseMaster-1.2.3.msi");
        File.WriteAllText(file, "msi");
        Assert.Equal(1, SignUpdateCommand.Run(["sign-update", file, "1.2.3"], null, new StringWriter()));
        Assert.False(File.Exists(file + ".sig"));
    }

}
