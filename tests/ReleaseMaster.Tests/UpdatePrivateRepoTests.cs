using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using ReleaseMaster.Update;

namespace ReleaseMaster.Tests;

/// <summary>Spielt GitHub mit privatem Repository: alles nur mit Token über die API, Dateien als Weiterleitung auf einen Speicher-Link.</summary>
public sealed class PrivateGitHub : HttpMessageHandler
{
    public const string Token = "github_pat_11ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
    public Dictionary<string, byte[]> Assets { get; } = new();
    public Dictionary<string, byte[]> Storage { get; } = new();
    public string? LatestJson { get; set; }
    public List<(string Url, string? Auth, string? Accept)> Requests { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var url = request.RequestUri!.ToString();
        var auth = request.Headers.Authorization?.ToString();
        Requests.Add((url, auth, request.Headers.Accept.ToString()));
        if (url.StartsWith("https://objects.example/", StringComparison.Ordinal))
            return Task.FromResult(Storage.TryGetValue(url, out var b) ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(b) } : new HttpResponseMessage(HttpStatusCode.NotFound));
        if (auth != "Bearer " + Token) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        if (url.EndsWith("/releases/latest") && LatestJson is not null)
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(LatestJson) });
        if (Assets.ContainsKey(url) && request.Headers.Accept.ToString() == "application/octet-stream")
        {
            var res = new HttpResponseMessage(HttpStatusCode.Found);
            res.Headers.Location = new Uri("https://objects.example/" + Path.GetFileName(url) + "?sig=kurzlebig");
            return Task.FromResult(res);
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}

public sealed class UpdatePrivateRepoTests : IDisposable
{
    private readonly TempData _d = new();
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly PrivateGitHub _gh = new();
    private readonly FakeLauncher _launcher = new();
    private readonly IDataProtectionProvider _dp = new EphemeralDataProtectionProvider();

    public void Dispose() { _key.Dispose(); _d.Dispose(); }

    private UpdateService Service()
    {
        _launcher.LogDir = _d.Dir;
        return new(_d.Db, _d.Dir, _ => new HttpClient(_gh, disposeHandler: false), _launcher,
            new UpdateEnvironment("windows", "x64", "0.1.142.0", [_key.ExportSubjectPublicKeyInfoPem()], "guykru/release-master"), _dp);
    }

    private void SetToken(string token) => _d.Db.Write(tx => { UpdateToken.Save(tx, _dp, token); return 0; });

    private void Publish(string version, string asset)
    {
        var file = Path.Combine(_d.Dir, asset);
        File.WriteAllText(file, "setup " + version);
        var sig = UpdateSignature.Sign(file, version, _key);
        const string api = "https://api.github.com/repos/guykru/release-master/releases/assets/";
        _gh.Assets[api + "1"] = []; _gh.Assets[api + "2"] = [];
        _gh.Storage["https://objects.example/1?sig=kurzlebig"] = File.ReadAllBytes(file);
        _gh.Storage["https://objects.example/2?sig=kurzlebig"] = Encoding.UTF8.GetBytes(sig);
        var browser = $"https://github.com/guykru/release-master/releases/download/v{version}/";
        _gh.LatestJson = $$"""
            {"tag_name":"v{{version}}","name":"Version {{version}}","body":"","html_url":"https://github.com/guykru/release-master/releases/tag/v{{version}}",
             "published_at":"2026-12-11T10:00:00Z","assets":[
              {"name":"{{asset}}","url":"{{api}}1","browser_download_url":"{{browser + asset}}","size":20},
              {"name":"{{asset}}.sig","url":"{{api}}2","browser_download_url":"{{browser + asset}}.sig","size":10}]}
            """;
    }

    [Fact]
    public async Task Ohne_Token_sagt_die_Suche_dass_ein_Lese_Token_noetig_ist()
    {
        Publish("0.1.150", "ReleaseMaster-0.1.150.msi");
        var s = await Service().CheckAsync(default);
        Assert.False(s.Available);
        Assert.Contains("Lese-Token", s.Message);
        Assert.All(_gh.Requests, r => Assert.Null(r.Auth));
    }

    [Fact]
    public async Task Status_bleibt_nach_erfolgloser_Suche_bei_der_Meldung()
    {
        Publish("0.1.150", "ReleaseMaster-0.1.150.msi");
        var svc = Service();
        await svc.CheckAsync(default);
        var s = svc.Status();
        Assert.NotNull(s.CheckedUtc);
        Assert.DoesNotContain("Noch nicht gesucht", s.Message);
        Assert.Contains("Lese-Token", s.Message);
    }

    [Fact]
    public async Task Mit_Token_wird_ueber_die_API_geladen_und_der_Token_geht_nie_an_das_Weiterleitungsziel()
    {
        Publish("0.1.150", "ReleaseMaster-0.1.150.msi");
        SetToken(PrivateGitHub.Token);
        var svc = Service();
        var s = await svc.CheckAsync(default);
        Assert.True(s.Available, s.Message);
        await svc.InstallLatestAsync("admin", default);

        Assert.Equal("ReleaseMaster-0.1.150.msi", Path.GetFileName(Assert.Single(_launcher.Started)));
        Assert.Contains(_gh.Requests, r => r.Url.StartsWith("https://objects.example/1", StringComparison.Ordinal));
        Assert.All(_gh.Requests.Where(r => !r.Url.StartsWith("https://api.github.com/", StringComparison.Ordinal)), r => Assert.Null(r.Auth));
        Assert.All(_gh.Requests.Where(r => r.Url.StartsWith("https://api.github.com/", StringComparison.Ordinal)), r => Assert.Equal("Bearer " + PrivateGitHub.Token, r.Auth));
    }

    [Fact]
    public void Token_liegt_nur_verschluesselt_in_der_Datenbank_und_nie_im_Audit()
    {
        SetToken(PrivateGitHub.Token);
        var stored = _d.Db.Query("SELECT value FROM settings WHERE key=$a", r => r.GetString(0), UpdateToken.Key).Single();
        Assert.DoesNotContain(PrivateGitHub.Token, stored);
        Assert.Equal(PrivateGitHub.Token, Service().Token().Token);
        Assert.DoesNotContain(_d.Db.Query("SELECT detail FROM audit", r => r.GetString(0)), d => d.Contains("github_pat_"));
    }

    [Fact]
    public void Token_eines_anderen_Servers_gilt_als_nicht_lesbar()
    {
        _d.Db.Write(tx => { UpdateToken.Save(tx, new EphemeralDataProtectionProvider(), PrivateGitHub.Token); return 0; });
        var (token, unreadable) = Service().Token();
        Assert.Null(token);
        Assert.True(unreadable);
    }

    [Theory]
    [InlineData("github_pat_11ABCDEFGHIJKLMNOPQRSTUVWXYZ", true)]
    [InlineData("ghp_abcdefghijklmnopqrstuvwxyz0123456789", true)]
    [InlineData("zu_kurz", false)]
    [InlineData("github_pat_11ABCDEFGHIJ\nKLMNOPQRSTUVWXYZ", false)]
    [InlineData("github_pat_11ABCDEFGHIJ KLMNOPQRSTUVWXYZ", false)]
    public void Tokenformat_wird_geprueft(string token, bool ok) => Assert.Equal(ok, UpdateToken.Valid(token));
}
