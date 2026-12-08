using Microsoft.Extensions.Configuration;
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
        Assert.Null(c["Auth"]!["Mode"]);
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
        using var cert = X509CertificateLoader.LoadPkcs12FromFile(path, (string)https["CertificatePassword"]!);
        Assert.True(cert.HasPrivateKey);
        Assert.Contains("releases.bank.local", cert.GetNameInfo(X509NameType.DnsName, false) + string.Join(",", SanNames(cert)));
        Assert.True(cert.NotAfter > DateTime.Now.AddDays(700));
    }

    [Fact]
    public void Configure_Server_KeepsExistingSelfSignedOnUpdate()
    {
        Apply("--mode", "Server", "--auth", "Windows", "--admin-group", "RM-Admins");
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
    public void Configure_LocalAuth_WithoutInitialAdmin_IsAllowed()
    {
        // Der erste Administrator wird dann in der Ersteinrichtung im Browser angelegt.
        Apply("--mode", "Server", "--auth", "Local");
        Assert.Equal("Local", (string?)Config()["Auth"]!["Mode"]);
    }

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

    [Theory]
    [InlineData("*")]
    [InlineData("a;b")]
    [InlineData("https://rm.bank.local")]
    [InlineData("rm bank")]
    public void ParseArgs_RejectsInvalidHostName(string host) =>
        Assert.Throws<SetupException>(() => SetupOptions.Parse(["--host", host]));

    [Fact]
    public void ParseArgs_AcceptsDnsName() =>
        Assert.Equal("rm-01.bank.local", SetupOptions.Parse(["--host", "rm-01.bank.local"]).HostName);

    [Fact]
    public void Configure_ToleratesCommentsInExistingFile()
    {
        Apply("--mode", "Server", "--admin-group", "RM-Admins");
        File.WriteAllText(ConfigPath, File.ReadAllText(ConfigPath).Replace("{\n  \"Server\"", "{\n  // vom Admin\n  \"Server\"") .TrimEnd().TrimEnd('}') + ",}");
        Apply("--port", "9443");
        Assert.Equal(9443, (int)Config()["Server"]!["Port"]!);
    }

    [Fact]
    public void Configure_ReturnsWhetherSomethingChanged()
    {
        Assert.True(ConfigureCommand.Apply(SetupOptions.Parse([]), _dir, _ => false, Fqdn));
        Assert.False(ConfigureCommand.Apply(SetupOptions.Parse([]), _dir, _ => false, Fqdn));
        Assert.True(ConfigureCommand.Apply(SetupOptions.Parse(["--port", "6000"]), _dir, _ => false, Fqdn));
    }

    [Fact]
    public void Rollback_RestoresPreviousFile()
    {
        Apply("--mode", "Server", "--port", "8443", "--admin-group", "RM-Admins");
        var before = File.ReadAllBytes(ConfigPath);
        Apply("--port", "9443");
        ConfigureCommand.Rollback(_dir);
        Assert.Equal(before, File.ReadAllBytes(ConfigPath));
    }

    [Fact]
    public void Rollback_AfterFirstWrite_RemovesFile()
    {
        Apply("--mode", "Server", "--admin-group", "RM-Admins");
        ConfigureCommand.Rollback(_dir);
        Assert.False(File.Exists(ConfigPath));
    }

    [Fact]
    public void Rollback_WithoutChange_KeepsFile()
    {
        Apply("--mode", "Server", "--admin-group", "RM-Admins");
        File.Delete(ConfigPath + ".bak");
        File.Delete(ConfigPath + ".new");
        var before = File.ReadAllBytes(ConfigPath);
        Apply();
        ConfigureCommand.Rollback(_dir);
        Assert.Equal(before, File.ReadAllBytes(ConfigPath));
    }

    [Fact]
    public void Run_LogsUnexpectedErrors()
    {
        File.WriteAllText(ConfigPath, "{ kaputt");
        Assert.Equal(1, ConfigureCommand.Run(["--port", "9443"], _dir));
        Assert.Contains("fehlgeschlagen", File.ReadAllText(Path.Combine(_dir, "setup.log")));
    }

    [Fact]
    public void ConfigSource_SitsAboveAppsettingsBelowUnprefixedEnv()
    {
        var b = new Microsoft.Extensions.Configuration.ConfigurationBuilder();
        b.AddEnvironmentVariables("ASPNETCORE_");
        b.AddInMemoryCollection(new Dictionary<string, string?> { ["Server:Port"] = "1111" }); // steht für appsettings.json
        b.AddEnvironmentVariables();
        b.AddInMemoryCollection(new Dictionary<string, string?> { ["Server:Mode"] = "Desktop" }); // Befehlszeile
        Apply("--mode", "Server", "--port", "8443", "--admin-group", "RM-Admins");
        AppConfig.AddTo(b, ConfigPath);
        var c = b.Build();
        Assert.Equal("8443", c["Server:Port"]);
        Assert.Equal("Desktop", c["Server:Mode"]);
    }

    [Fact]
    public void Configure_PortInUse_FailsWithClearMessageAndKeepsFile()
    {
        Apply("--mode", "Server", "--port", "8443", "--admin-group", "RM-Admins");
        var before = File.ReadAllBytes(ConfigPath);
        var e = Assert.Throws<SetupException>(() => ConfigureCommand.Apply(SetupOptions.Parse(["--port", "9443"]), _dir, _ => false, Fqdn, port => port != 9443));
        Assert.Contains("9443", e.Message);
        Assert.Equal(before, File.ReadAllBytes(ConfigPath));
    }

    [Fact]
    public void Configure_UnchangedPort_IsNotChecked()
    {
        Apply("--mode", "Server", "--port", "8443", "--admin-group", "RM-Admins");
        ConfigureCommand.Apply(SetupOptions.Parse(["--admin-group", "Andere"]), _dir, _ => false, Fqdn, _ => false);
        Assert.Equal("Andere", (string?)Config()["Auth"]!["AdminGroup"]);
    }

    [Fact]
    public void PortCheck_DetectsListener()
    {
        using var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        Assert.False(ConfigureCommand.PortFree(port));
    }

    private static IEnumerable<string> SanNames(X509Certificate2 c) =>
        c.Extensions.OfType<X509SubjectAlternativeNameExtension>().SelectMany(e => e.EnumerateDnsNames());
}
