using System.Text.Json;
using Microsoft.Extensions.Configuration;
using ReleaseMaster.Setup;
using ReleaseMaster.Update;
using Xunit;

namespace ReleaseMaster.Tests;

public sealed class ServiceAccountTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rm-konto-" + Guid.NewGuid().ToString("N"));

    public ServiceAccountTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void SID_des_Dienstkontos_wird_wie_von_Windows_berechnet() =>
        // Bekannter Wert: NT SERVICE\TrustedInstaller.
        Assert.Equal("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", ServiceAccount.SidFor("TrustedInstaller"));

    [Fact]
    public void Dienstkonto_darf_den_Update_Helfer_nur_starten() =>
        Assert.EndsWith($"(A;;CCLCRPLORC;;;{ServiceAccount.Sid})", ServiceAccount.HelperServiceSddl(ServiceAccount.Sid));

    private IConfiguration Load()
    {
        var b = new ConfigurationBuilder();
        AppConfig.AddTo(b, AppConfig.PathIn(_dir));
        return b.Build();
    }

    [Fact]
    public void Abschnitt_aus_config_app_json_ersetzt_den_aus_config_json_ganz()
    {
        File.WriteAllText(AppConfig.PathIn(_dir), """{"Auth":{"Mode":"Windows","InitialAdmin":"bob"},"Update":{"TrustedKeys":["k"]}}""");
        File.WriteAllText(AppConfig.OverlayIn(_dir), """{"Auth":{"Mode":"Local"},"Update":{"TrustedKeys":["fremd"]}}""");
        var c = Load();
        Assert.Equal("Local", c["Auth:Mode"]);
        Assert.Null(c["Auth:InitialAdmin"]);
        // Update-Schlüssel kommen nie aus der Datei, die der Dienst schreiben kann.
        Assert.Equal("k", c["Update:TrustedKeys:0"]);
    }

    [Fact]
    public void Ohne_Dateien_ist_die_Konfiguration_leer() => Assert.Null(Load()["Auth:Mode"]);

    [Fact]
    public void Setup_mit_Angaben_uebernimmt_den_wiederhergestellten_Stand_in_config_json()
    {
        ConfigureCommand.Apply(SetupOptions.Parse(["--mode", "Desktop"]), _dir, _ => false, "srv");
        File.WriteAllText(AppConfig.OverlayIn(_dir), """{"Auth":{"Mode":"Local"},"General":{"Company":"Alt AG"}}""");

        ConfigureCommand.Apply(SetupOptions.Parse(["--port", "5081"]), _dir, _ => false, "srv");
        Assert.False(File.Exists(AppConfig.OverlayIn(_dir)));
        var cfg = AppConfig.Read(AppConfig.PathIn(_dir))!;
        Assert.Equal("Local", (string?)cfg["Auth"]!["Mode"]);
        Assert.Equal("Alt AG", (string?)cfg["General"]!["Company"]);

        // Scheitert die Installation danach, ist alles wie vorher.
        ConfigureCommand.Rollback(_dir);
        Assert.True(File.Exists(AppConfig.OverlayIn(_dir)));
        Assert.Null(AppConfig.Read(AppConfig.PathIn(_dir))!["General"]);
    }

    [Fact]
    public void Setup_ohne_Angaben_laesst_config_app_json_stehen()
    {
        ConfigureCommand.Apply(SetupOptions.Parse(["--mode", "Desktop"]), _dir, _ => false, "srv");
        File.WriteAllText(AppConfig.OverlayIn(_dir), """{"Auth":{"Mode":"Local"}}""");
        Assert.False(ConfigureCommand.Apply(new SetupOptions(), _dir, _ => false, "srv"));
        Assert.True(File.Exists(AppConfig.OverlayIn(_dir)));
    }

    [Fact]
    public void Helfer_traegt_auf_Bitte_das_Zertifikatsrecht_nach()
    {
        var data = Path.Combine(_dir, "data");
        var root = Path.Combine(_dir, "helper");
        var calls = 0;
        var launcher = new HelperLauncher(data, root, () => { });
        Assert.True(launcher.RequestCertificateFix(DateTime.UtcNow));
        var helper = new UpdateHelper(data, root, new UpdateEnvironment("windows", "x64", "1.0.0.0", [], ""), new NoInstaller(), () => { calls++; return "Recht gesetzt"; });
        Assert.Equal(0, helper.Run());
        Assert.Equal(1, calls);
        Assert.Contains("Recht gesetzt", File.ReadAllText(UpdateHelperPaths.CertificateLog(root)));
        Assert.False(File.Exists(UpdateHelperPaths.OrderFile(data)));
        // Höchstens einmal pro Stunde, sonst würde ein fehlender Schlüssel den Dienst immer wieder neu starten.
        Assert.False(launcher.RequestCertificateFix(DateTime.UtcNow));
        Assert.True(launcher.RequestCertificateFix(DateTime.UtcNow.AddHours(2)));
    }

    [Fact]
    public void Unbekannte_Auftragsart_wird_abgelehnt()
    {
        var data = Path.Combine(_dir, "data");
        Directory.CreateDirectory(UpdateHelperPaths.OrderDir(data));
        File.WriteAllText(UpdateHelperPaths.OrderFile(data), JsonSerializer.Serialize(new { file = "x", sig = "y", user = "u", kind = "shell" }));
        var helper = new UpdateHelper(data, Path.Combine(_dir, "helper"), new UpdateEnvironment("windows", "x64", "1.0.0.0", [], ""), new NoInstaller());
        Assert.Equal(UpdateHelper.Rejected, helper.Run());
    }

    [Fact]
    public void Schreiben_mit_vollen_Rechten_folgt_keinem_Verweis()
    {
        if (OperatingSystem.IsWindows()) return;
        var target = Path.Combine(_dir, "fremd.txt");
        File.WriteAllText(target, "unverändert");
        var link = Path.Combine(_dir, "config.json.tmp");
        File.CreateSymbolicLink(link, target);
        DataDir.WriteNew(link, "neu");
        Assert.Equal("unverändert", File.ReadAllText(target));
        Assert.Null(new FileInfo(link).LinkTarget);
        Assert.Equal("neu", File.ReadAllText(link));
    }

    [Fact]
    public void Ohne_Dienstkonto_bleibt_der_Datenordner_privat()
    {
        if (OperatingSystem.IsWindows()) return;
        DataDir.EnsureProtected(_dir);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(_dir));
    }

    private sealed class NoInstaller : IInstallerRunner
    {
        public int Run(string setupPath, string logPath) => throw new InvalidOperationException("darf nicht laufen");
    }
}
