using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Configuration;
using ReleaseMaster.Setup;

namespace ReleaseMaster.Tests;

public sealed class ListenPlanTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rm-lp-" + Guid.NewGuid().ToString("N"));
    public ListenPlanTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static IConfiguration Cfg(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    private static X509Certificate2? NoStore(string _) => null;

    private (string, string) Pfx()
    {
        var (path, pw) = SelfSignedCert.Create(_dir, ["srv01"]);
        return (path, pw);
    }

    [Fact]
    public void Resolve_Default_IsLocalHttp5080()
    {
        var p = ListenPlan.Resolve(Cfg(), authAvailable: true, NoStore);
        Assert.False(p.AnyIp);
        Assert.Equal(5080, p.Port);
        Assert.Null(p.Certificate);
        Assert.Null(p.Warning);
    }

    [Fact]
    public void Resolve_Desktop_UsesConfiguredPort()
    {
        var p = ListenPlan.Resolve(Cfg(("Server:Mode", "Desktop"), ("Server:Port", "6000")), true, NoStore);
        Assert.Equal(6000, p.Port);
        Assert.False(p.AnyIp);
    }

    [Fact]
    public void Resolve_Server_WithCert_NoAuth_IsLocalHttpsWithWarning()
    {
        var (path, pw) = Pfx();
        var p = ListenPlan.Resolve(Cfg(("Server:Mode", "Server"), ("Server:Port", "8443"),
            ("Https:CertificatePath", path), ("Https:CertificatePassword", pw)), authAvailable: false, NoStore);
        Assert.False(p.AnyIp);
        Assert.Equal(8443, p.Port);
        Assert.NotNull(p.Certificate);
        Assert.Contains("Anmeldung", p.Warning);
        Assert.True(p.UrlsIgnored);
    }

    [Fact]
    public void Resolve_Server_WithCert_Auth_IsAnyIpHttps()
    {
        var (path, pw) = Pfx();
        var p = ListenPlan.Resolve(Cfg(("Server:Mode", "Server"), ("Server:Port", "443"),
            ("Https:CertificatePath", path), ("Https:CertificatePassword", pw)), authAvailable: true, NoStore);
        Assert.True(p.AnyIp);
        Assert.Equal(443, p.Port);
        Assert.True(p.Certificate!.HasPrivateKey);
        Assert.Null(p.Warning);
        Assert.False(p.UrlsIgnored);
    }

    [Fact]
    public void Resolve_Server_CertMissing_IsLocalOnlyWithError()
    {
        var p = ListenPlan.Resolve(Cfg(("Server:Mode", "Server"), ("Server:Port", "443"),
            ("Https:CertificatePath", Path.Combine(_dir, "fehlt.pfx"))), authAvailable: true, NoStore);
        Assert.False(p.AnyIp);
        Assert.Null(p.Certificate);
        Assert.Contains("fehlt.pfx", p.Warning);
    }

    [Fact]
    public void Resolve_Server_WrongPassword_IsLocalOnlyWithError()
    {
        var (path, _) = Pfx();
        var p = ListenPlan.Resolve(Cfg(("Server:Mode", "Server"), ("Https:CertificatePath", path),
            ("Https:CertificatePassword", "falsch")), authAvailable: true, NoStore);
        Assert.False(p.AnyIp);
        Assert.Null(p.Certificate);
        Assert.NotNull(p.Warning);
    }

    [Fact]
    public void Resolve_Server_ThumbprintNotInStore_IsLocalOnlyWithError()
    {
        var p = ListenPlan.Resolve(Cfg(("Server:Mode", "Server"), ("Https:CertificateThumbprint", "AABBCCDDEEFF00112233445566778899AABBCCDD")),
            authAvailable: true, NoStore);
        Assert.False(p.AnyIp);
        Assert.Contains("AABBCCDDEEFF00112233445566778899AABBCCDD", p.Warning);
    }

    [Fact]
    public void Resolve_Server_ThumbprintFromStore_IsAnyIp()
    {
        var (path, pw) = Pfx();
        var cert = X509CertificateLoader.LoadPkcs12FromFile(path, pw);
        var p = ListenPlan.Resolve(Cfg(("Server:Mode", "Server"), ("Https:CertificateThumbprint", cert.Thumbprint)),
            authAvailable: true, t => t == cert.Thumbprint ? cert : null);
        Assert.True(p.AnyIp);
        Assert.Same(cert, p.Certificate);
    }
}
