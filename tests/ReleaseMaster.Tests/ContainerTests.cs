using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using ReleaseMaster.Setup;

namespace ReleaseMaster.Tests;

/// <summary>Betrieb im Container: hinter einem Reverse Proxy, Geheimnisse aus Dateien.</summary>
public sealed class ContainerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rm-ct-" + Guid.NewGuid().ToString("N"));
    public ContainerTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static IConfiguration Cfg(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    [Fact]
    public void Hinter_Proxy_lauscht_HTTP_8080_im_Netz_ohne_Zertifikat()
    {
        var p = ListenPlan.Resolve(Cfg(("Server:Mode", "Server"), ("Server:BehindProxy", "true"), ("Server:TrustedProxies", "172.30.0.0/24")), true, _ => null);
        Assert.True(p.AnyIp);
        Assert.Equal(8080, p.Port);
        Assert.Null(p.Certificate);
        Assert.NotNull(p.Proxy);
        Assert.Null(p.Warning);
    }

    [Fact]
    public void Hinter_Proxy_ohne_Proxyadresse_bleibt_lokal()
    {
        var p = ListenPlan.Resolve(Cfg(("Server:Mode", "Server"), ("Server:BehindProxy", "true")), true, _ => null);
        Assert.False(p.AnyIp);
        Assert.Null(p.Proxy);
        Assert.Contains("TrustedProxies", p.Warning);
    }

    [Fact]
    public void Proxy_Schalter_gilt_nur_im_Servermodus()
    {
        var p = ListenPlan.Resolve(Cfg(("Server:BehindProxy", "true"), ("Server:TrustedProxies", "10.0.0.1")), true, _ => null);
        Assert.False(p.AnyIp);
        Assert.Null(p.Proxy);
    }

    [Theory]
    [InlineData("0.0.0.0/0")]
    [InlineData("10.0.0.0/4")]
    [InlineData("kein-ip")]
    [InlineData("10.0.0.0/99")]
    [InlineData("")]
    public void Ungueltige_oder_zu_grosse_Proxyangaben_werden_abgelehnt(string value)
    {
        var (plan, error) = ProxyPlan.Parse(value);
        Assert.Null(plan);
        Assert.NotNull(error);
    }

    [Fact]
    public void Proxyadressen_und_Netze_werden_erkannt()
    {
        var (plan, _) = ProxyPlan.Parse("10.1.2.3; 172.30.0.0/24");
        Assert.NotNull(plan);
        Assert.True(plan!.Trusts(IPAddress.Parse("10.1.2.3")));
        Assert.True(plan.Trusts(IPAddress.Parse("::ffff:172.30.0.9")));
        Assert.False(plan.Trusts(IPAddress.Parse("172.30.1.9")));
        Assert.False(plan.Trusts(IPAddress.Loopback));
        Assert.False(plan.Trusts(null));
    }

    /// <summary>Kleine Anwendung mit derselben Proxy-Prüfung; die Absenderadresse kommt aus der Kopfzeile X-Test-Remote.</summary>
    private static async Task<HttpClient> ProxyApp()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.Use((ctx, next) =>
        {
            ctx.Connection.RemoteIpAddress = IPAddress.Parse(ctx.Request.Headers["X-Test-Remote"].ToString());
            return next(ctx);
        });
        ProxyPlan.Parse("172.30.0.0/24").Plan!.UseIn(app);
        app.MapGet("/api/health", () => "ok");
        app.MapGet("/api/wer", (HttpContext c) => $"{c.Request.Scheme} {c.Connection.RemoteIpAddress}");
        await app.StartAsync();
        return app.GetTestClient();
    }

    private static HttpRequestMessage Req(string path, string remote, string? proto = null, string? forwardedFor = null)
    {
        var r = new HttpRequestMessage(HttpMethod.Get, path);
        r.Headers.Add("X-Test-Remote", remote);
        if (proto is not null) r.Headers.Add("X-Forwarded-Proto", proto);
        if (forwardedFor is not null) r.Headers.Add("X-Forwarded-For", forwardedFor);
        return r;
    }

    [Fact]
    public async Task Anfrage_ueber_Proxy_mit_HTTPS_kommt_durch_und_nennt_den_Client()
    {
        var http = await ProxyApp();
        var res = await http.SendAsync(Req("/api/wer", "172.30.0.5", "https", "203.0.113.7"));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("https 203.0.113.7", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Direkter_Zugriff_am_Proxy_vorbei_wird_abgelehnt_auch_mit_gefaelschten_Kopfzeilen()
    {
        var http = await ProxyApp();
        var res = await http.SendAsync(Req("/api/wer", "192.168.1.50", "https", "172.30.0.5"));
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task Proxy_ohne_HTTPS_wird_abgelehnt()
    {
        var http = await ProxyApp();
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req("/api/wer", "172.30.0.5"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req("/api/wer", "172.30.0.5", "http"))).StatusCode);
    }

    [Fact]
    public async Task Zustandsabfrage_aus_dem_Container_selbst_geht_ohne_Proxy()
    {
        var http = await ProxyApp();
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Req("/api/health", "127.0.0.1"))).StatusCode);
        // Nur die Zustandsabfrage: alles andere auch lokal nur über den Proxy.
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req("/api/wer", "127.0.0.1", "https"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req("/api/health", "192.168.1.50"))).StatusCode);
    }

    [Fact]
    public void Geheimnis_aus_Datei_ersetzt_den_Wert()
    {
        var file = Path.Combine(_dir, "oidc");
        File.WriteAllText(file, "s3cret\n");
        var values = SecretFiles.Read(Cfg(("Auth:Oidc:ClientSecret_FILE", file)));
        Assert.Equal("s3cret", values["Auth:Oidc:ClientSecret"]);
    }

    [Fact]
    public void Fehlende_Geheimnisdatei_verhindert_den_Start()
    {
        var e = Assert.Throws<InvalidOperationException>(() => SecretFiles.Read(Cfg(("Https:CertificatePassword_FILE", Path.Combine(_dir, "fehlt")))));
        Assert.Contains("Https:CertificatePassword_FILE", e.Message);
    }
}

public sealed class HealthCheckHostTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("*", null)]
    [InlineData("rm.firma.ch;rm2.firma.ch", "rm.firma.ch")]
    [InlineData("*.firma.ch", "health.firma.ch")]
    public void Zustandsabfrage_nennt_einen_erlaubten_Namen(string? allowed, string? expected) =>
        Assert.Equal(expected, ReleaseMaster.Setup.HealthCheck.HostFor(allowed));
}

public sealed class SecretFilesScopeTests
{
    [Fact]
    public void Fremde_FILE_Variablen_werden_nicht_gelesen()
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PIP_CONFIG_FILE"] = "/gibt/es/nicht",
            ["General:Irgendwas_FILE"] = "/etc/hostname",
        }).Build();
        Assert.Empty(SecretFiles.Read(cfg));
    }
}
