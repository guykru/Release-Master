using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using ReleaseMaster.Setup;

namespace ReleaseMaster.Tests;

public sealed class ConfigureTests : IDisposable
{
    private const string Fqdn = "srv01.bank.local";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rm-cfg-" + Guid.NewGuid().ToString("N"));
    private string ConfigPath => AppConfig.PathIn(_dir);

    public ConfigureTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private void Apply(params string[] args) =>
        ConfigureCommand.Apply(SetupOptions.Parse(args), _dir, _ => false, Fqdn);

    private JsonNode Config() => JsonNode.Parse(File.ReadAllText(ConfigPath))!;

    [Theory]
    [InlineData("0")]
    [InlineData("70000")]
    [InlineData("abc")]
    public void ParseArgs_RejectsInvalidPort(string port) =>
        Assert.Throws<SetupException>(() => SetupOptions.Parse(["--port", port]));

    [Fact]
    public void ParseArgs_RejectsUnknownMode() =>
        Assert.Throws<SetupException>(() => SetupOptions.Parse(["--mode", "Cluster"]));

    [Fact]
    public void ParseArgs_RejectsUnknownAuth() =>
        Assert.Throws<SetupException>(() => SetupOptions.Parse(["--auth", "Kerberos"]));

    [Fact]
    public void ParseArgs_RejectsUnknownOption() =>
        Assert.Throws<SetupException>(() => SetupOptions.Parse(["--colour", "blue"]));

    [Fact]
    public void ParseArgs_NormalizesThumbprint()
    {
        var o = SetupOptions.Parse(["--cert-thumbprint", "‎aa bb cc dd ee ff 00 11 22 33 44 55 66 77 88 99 aa bb cc dd"]);
        Assert.Equal("AABBCCDDEEFF00112233445566778899AABBCCDD", o.CertThumbprint);
    }

    [Fact]
    public void ParseArgs_ModeAndAuthAreCaseInsensitive()
    {
        var o = SetupOptions.Parse(["--mode", "server", "--auth", "oidc"]);
        Assert.Equal("Server", o.Mode);
        Assert.Equal("Oidc", o.AuthMode);
    }

    [Fact]
    public void Configure_CreatesDesktopDefaults()
    {
        Apply();
        var c = Config();
        Assert.Equal("Desktop", (string?)c["Server"]!["Mode"]);
        Assert.Equal(5080, (int)c["Server"]!["Port"]!);
        Assert.Equal("Windows", (string?)c["Auth"]!["Mode"]);
    }

    [Fact]
    public void Configure_WithoutArgs_KeepsExistingFile()
    {
        Apply("--mode", "Server", "--port", "8443", "--auth", "Windows", "--admin-group", "RM-Admins");
        var before = File.ReadAllBytes(ConfigPath);
        Apply();
        Assert.Equal(before, File.ReadAllBytes(ConfigPath));
    }

    [Fact]
    public void Configure_OnlyChangesGivenKeys()
    {
        Apply("--mode", "Server", "--port", "8443", "--auth", "Windows", "--admin-group", "RM-Admins");
        Apply("--port", "9443");
        var c = Config();
        Assert.Equal(9443, (int)c["Server"]!["Port"]!);
        Assert.Equal("Server", (string?)c["Server"]!["Mode"]);
        Assert.Equal("RM-Admins", (string?)c["Auth"]!["AdminGroup"]);
    }

    [Fact]
    public void Configure_Server_DefaultPort443()
    {
        Apply("--mode", "Server", "--admin-group", "RM-Admins");
        Assert.Equal(443, (int)Config()["Server"]!["Port"]!);
    }

    [Fact]
    public void Configure_Server_WithoutCert_CreatesSelfSigned()
    {
        Apply("--mode", "Server", "--host", "releases.bank.local", "--admin-group", "RM-Admins");
        var https = Config()["Https"]!;
        var path = (string)https["CertificatePath"]!;
        Assert.True(File.Exists(path));
        using var cert = new X509Certificate2(path, (string)https["CertificatePassword"]!);
        Assert.True(cert.HasPrivateKey);
        Assert.Contains("releases.bank.local", cert.GetNameInfo(X509NameType.DnsName, false) + string.Join(",", SanNames(cert)));
        Assert.True(cert.NotAfter > DateTime.Now.AddDays(700));
    }

    [Fact]
    public void Configure_Server_KeepsExistingSelfSignedOnUpdate()
    {
        Apply("--mode", "Server", "--admin-group", "RM-Admins");
        var first = (string)Config()["Https"]!["CertificatePath"]!;
        var bytes = File.ReadAllBytes(first);
        Apply("--mode", "Server");
        Assert.Equal(bytes, File.ReadAllBytes((string)Config()["Https"]!["CertificatePath"]!));
    }

    [Fact]
    public void Configure_Server_UnknownThumbprint_Fails()
    {
        var e = Assert.Throws<SetupException>(() =>
            Apply("--mode", "Server", "--cert-thumbprint", "AABBCCDDEEFF00112233445566778899AABBCCDD", "--admin-group", "x"));
        Assert.Contains("AABBCCDDEEFF00112233445566778899AABBCCDD", e.Message);
        Assert.False(File.Exists(ConfigPath));
    }

    [Fact]
    public void Configure_Server_KnownThumbprint_ReplacesSelfSigned()
    {
        Apply("--mode", "Server", "--admin-group", "RM-Admins");
        ConfigureCommand.Apply(SetupOptions.Parse(["--cert-thumbprint", "AABBCCDDEEFF00112233445566778899AABBCCDD"]), _dir, _ => true, Fqdn);
        var https = Config()["Https"]!;
        Assert.Equal("AABBCCDDEEFF00112233445566778899AABBCCDD", (string?)https["CertificateThumbprint"]);
        Assert.Null(https["CertificatePath"]);
        Assert.Null(https["CertificatePassword"]);
    }

    [Fact]
    public void Configure_Server_AllowedHostsContainShortAndFqdn()
    {
        Apply("--mode", "Server", "--host", "releases.bank.local", "--admin-group", "RM-Admins");
        var hosts = ((string)Config()["AllowedHosts"]!).Split(';');
        Assert.Contains("releases.bank.local", hosts);
        Assert.Contains("releases", hosts);
        Assert.Contains("srv01.bank.local", hosts);
        Assert.Contains("srv01", hosts);
        Assert.Contains("localhost", hosts);
    }

    [Fact]
    public void Configure_LocalAuth_RequiresInitialAdmin() =>
        Assert.Throws<SetupException>(() => Apply("--mode", "Server", "--auth", "Local"));

    [Fact]
    public void Configure_Server_WindowsAuth_RequiresAdminGroup() =>
        Assert.Throws<SetupException>(() => Apply("--mode", "Server", "--auth", "Windows"));

    [Fact]
    public void Run_ReturnsOneAndLeavesFileOnError()
    {
        Apply("--mode", "Server", "--port", "8443", "--admin-group", "RM-Admins");
        var before = File.ReadAllBytes(ConfigPath);
        Assert.Equal(1, ConfigureCommand.Run(["--port", "abc"], _dir));
        Assert.Equal(before, File.ReadAllBytes(ConfigPath));
    }

    private static IEnumerable<string> SanNames(X509Certificate2 c) =>
        c.Extensions.OfType<X509SubjectAlternativeNameExtension>().SelectMany(e => e.EnumerateDnsNames());
}
