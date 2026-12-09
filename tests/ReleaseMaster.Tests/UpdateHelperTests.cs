using System.Security.Cryptography;
using System.Text.Json;
using ReleaseMaster.Update;
using Xunit;

namespace ReleaseMaster.Tests;

public sealed class UpdateHelperTests : IDisposable
{
    private sealed class FakeInstaller(int code = 0) : IInstallerRunner
    {
        public List<(string Setup, byte[] Content)> Runs { get; } = new();
        public int Run(string setupPath, string logPath)
        {
            Runs.Add((setupPath, File.ReadAllBytes(setupPath)));
            return code;
        }
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rm-helper-" + Guid.NewGuid().ToString("N"));
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private string Data => Path.Combine(_dir, "data");
    private string Root => Path.Combine(_dir, "helper");

    public UpdateHelperTests() => Directory.CreateDirectory(Path.Combine(Data, "updates"));

    public void Dispose()
    {
        _key.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private UpdateHelper Helper(FakeInstaller installer, string installed = "0.1.142.0", string os = "windows") =>
        new(Data, Root, new UpdateEnvironment(os, "x64", installed, [_key.ExportSubjectPublicKeyInfoPem()], ""), installer);

    /// <summary>Legt ein signiertes Setup in den Update-Ordner und den Auftrag dazu.</summary>
    private string Order(string version = "0.1.150", string? file = null, Action<string>? tamper = null, string? orderFile = null)
    {
        var name = file ?? $"ReleaseMaster-{version}.msi";
        var setup = Path.Combine(Data, "updates", name);
        File.WriteAllText(setup, "setup " + version);
        var sig = UpdateSignature.Sign(setup, version, _key);
        tamper?.Invoke(setup);
        Directory.CreateDirectory(UpdateHelperPaths.OrderDir(Data));
        File.WriteAllText(UpdateHelperPaths.OrderFile(Data),
            JsonSerializer.Serialize(new UpdateOrder(orderFile ?? name, sig, "admin"), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        return UpdateHelperPaths.LogFile(Root, version);
    }

    private static string Exit(string log) => File.ReadAllText(UpdateService.ExitFile(log)).Trim();

    [Theory]
    [InlineData("../../ausserhalb", null)]
    [InlineData("0.1.150", "ABSOLUT")]
    [InlineData("0.1.150", "../ReleaseMaster-0.1.150.msi")]
    public void Angaben_im_Auftrag_werden_nie_zu_fremden_Pfaden(string version, string? file)
    {
        // Das Dienstkonto schreibt den Auftrag. Version und Dateiname sind ungeprüft und dürfen den Helfer
        // (SYSTEM/root) weder ausserhalb seiner Ordner löschen noch schreiben lassen.
        var victim = Path.Combine(_dir, "opfer.txt");
        File.WriteAllText(victim, "bleibt");
        var name = file == "ABSOLUT" ? victim : file ?? "ReleaseMaster-0.1.150.msi";
        var sig = JsonSerializer.Serialize(new { file = name, version, sha256 = "00", signature = "AAAA" });
        Directory.CreateDirectory(UpdateHelperPaths.OrderDir(Data));
        File.WriteAllText(UpdateHelperPaths.OrderFile(Data),
            JsonSerializer.Serialize(new UpdateOrder(name, sig, "admin"), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var installer = new FakeInstaller();
        Assert.NotEqual(0, Helper(installer).Run());
        Assert.Empty(installer.Runs);
        Assert.Equal("bleibt", File.ReadAllText(victim));
        var outside = Directory.GetFiles(_dir, "*", SearchOption.AllDirectories)
            .Where(f => !f.StartsWith(Root, StringComparison.Ordinal) && !f.StartsWith(Data, StringComparison.Ordinal) && f != victim);
        Assert.Empty(outside);
        Assert.Equal(["update-unbekannt.log", "update-unbekannt.log.exit"],
            Directory.GetFiles(UpdateHelperPaths.StatusDir(Root)).Select(f => Path.GetFileName(f)!).Order().ToArray());
    }

    [Fact]
    public void Protokoll_wird_nie_ueber_einen_Verweis_geschrieben()
    {
        if (OperatingSystem.IsWindows()) return;
        var victim = Path.Combine(_dir, "opfer.txt");
        File.WriteAllText(victim, "bleibt");
        var log = Order(tamper: f => File.AppendAllText(f, "x"));
        Directory.CreateDirectory(UpdateHelperPaths.StatusDir(Root));
        File.CreateSymbolicLink(UpdateService.ExitFile(log), victim);
        Assert.NotEqual(0, Helper(new FakeInstaller()).Run());
        Assert.Equal("bleibt", File.ReadAllText(victim));
    }

    [Fact]
    public void Ohne_Auftrag_passiert_nichts()
    {
        var installer = new FakeInstaller();
        Assert.Equal(0, Helper(installer).Run());
        Assert.Empty(installer.Runs);
    }

    [Fact]
    public void Gueltiger_Auftrag_installiert_eine_eigene_Kopie()
    {
        var installer = new FakeInstaller();
        var log = Order();
        Assert.Equal(0, Helper(installer).Run());

        var run = Assert.Single(installer.Runs);
        Assert.StartsWith(UpdateHelperPaths.WorkDir(Root), run.Setup);
        Assert.Equal("setup 0.1.150", System.Text.Encoding.UTF8.GetString(run.Content));
        Assert.Equal("0", Exit(log));
        Assert.False(File.Exists(UpdateHelperPaths.OrderFile(Data)));
        Assert.Empty(Directory.GetFiles(UpdateHelperPaths.WorkDir(Root)));
        Assert.Contains("angestossen von admin", File.ReadAllText(log));
    }

    [Fact]
    public void Fehler_des_Setups_wird_zurueckgemeldet()
    {
        var log = Order();
        Assert.Equal(1603, Helper(new FakeInstaller(1603)).Run());
        Assert.Equal("1603", Exit(log));
    }

    [Fact]
    public void Veraenderte_Datei_wird_abgelehnt()
    {
        var installer = new FakeInstaller();
        var log = Order(tamper: f => File.AppendAllText(f, "x"));
        Assert.Equal(UpdateHelper.Rejected, Helper(installer).Run());
        Assert.Empty(installer.Runs);
        Assert.Equal("-1", Exit(log));
        Assert.Contains("abgelehnt", File.ReadAllText(log));
        Assert.False(File.Exists(UpdateHelperPaths.OrderFile(Data)));
        Assert.Empty(Directory.GetFiles(UpdateHelperPaths.WorkDir(Root)));
    }

    [Fact]
    public void Gleiche_oder_aeltere_Version_wird_abgelehnt()
    {
        var installer = new FakeInstaller();
        var log = Order("0.1.142");
        Assert.Equal(UpdateHelper.Rejected, Helper(installer).Run());
        Assert.Empty(installer.Runs);
        Assert.Contains("nicht neuer", File.ReadAllText(log));
    }

    [Fact]
    public void Datei_fuer_anderes_System_wird_abgelehnt()
    {
        var installer = new FakeInstaller();
        Order(file: "ReleaseMaster-0.1.150-osx-arm64.pkg");
        Assert.Equal(UpdateHelper.Rejected, Helper(installer).Run());
        Assert.Empty(installer.Runs);
    }

    [Fact]
    public void Dateiname_im_Auftrag_muss_zur_Signatur_passen()
    {
        var installer = new FakeInstaller();
        Order(orderFile: "../../anderes.msi");
        Assert.Equal(UpdateHelper.Rejected, Helper(installer).Run());
        Assert.Empty(installer.Runs);
    }

    [Fact]
    public void Kaputter_Auftrag_wird_abgelehnt_und_entfernt()
    {
        Directory.CreateDirectory(UpdateHelperPaths.OrderDir(Data));
        File.WriteAllText(UpdateHelperPaths.OrderFile(Data), "{kein json");
        Assert.Equal(UpdateHelper.Rejected, Helper(new FakeInstaller()).Run());
        Assert.False(File.Exists(UpdateHelperPaths.OrderFile(Data)));
        Assert.Equal("-1", Exit(UpdateHelperPaths.LogFile(Root, "unbekannt")));
    }

    [Fact]
    public void Zu_grosser_Auftrag_wird_nicht_gelesen()
    {
        Directory.CreateDirectory(UpdateHelperPaths.OrderDir(Data));
        File.WriteAllText(UpdateHelperPaths.OrderFile(Data), new string(' ', UpdateHelper.MaxOrderBytes + 1));
        Assert.Equal(UpdateHelper.Rejected, Helper(new FakeInstaller()).Run());
        Assert.Contains("zu gross", File.ReadAllText(UpdateHelperPaths.LogFile(Root, "unbekannt")));
    }

    [Fact]
    public void Setup_als_Verweis_wird_nicht_gelesen()
    {
        if (OperatingSystem.IsWindows()) return;
        var installer = new FakeInstaller();
        Order();
        var setup = Path.Combine(Data, "updates", "ReleaseMaster-0.1.150.msi");
        var real = Path.Combine(_dir, "geheim.msi");
        File.Move(setup, real);
        File.CreateSymbolicLink(setup, real);
        Assert.Equal(UpdateHelper.Rejected, Helper(installer).Run());
        Assert.Empty(installer.Runs);
        Assert.True(File.Exists(real));
    }

    [Fact]
    public void Auftragsordner_als_Verweis_wird_weder_gelesen_noch_geleert()
    {
        if (OperatingSystem.IsWindows()) return;
        var elsewhere = Path.Combine(_dir, "fremd");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, "auftrag.json"), "{}");
        Directory.CreateSymbolicLink(UpdateHelperPaths.OrderDir(Data), elsewhere);
        Assert.Equal(UpdateHelper.Rejected, Helper(new FakeInstaller()).Run());
        Assert.True(File.Exists(Path.Combine(elsewhere, "auftrag.json")));
    }

    [Fact]
    public void Status_ist_lesbar_Arbeitsordner_nicht()
    {
        if (OperatingSystem.IsWindows()) return;
        Order();
        Helper(new FakeInstaller()).Run();
        Assert.True(File.GetUnixFileMode(UpdateHelperPaths.StatusDir(Root)).HasFlag(UnixFileMode.OtherRead));
        Assert.False(File.GetUnixFileMode(UpdateHelperPaths.WorkDir(Root)).HasFlag(UnixFileMode.OtherRead));
    }

    [Fact]
    public void Dienst_legt_den_Auftrag_ab_und_stoesst_den_Helfer_an()
    {
        var triggered = 0;
        var launcher = new HelperLauncher(Data, Root, () => triggered++);
        var setup = Path.Combine(Data, "updates", "ReleaseMaster-0.1.150.msi");
        File.WriteAllText(setup, "x");
        launcher.Launch(setup, "{\"sig\":1}", "admin");
        Assert.Equal(1, triggered);
        var order = JsonSerializer.Deserialize<UpdateOrder>(File.ReadAllText(UpdateHelperPaths.OrderFile(Data)), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal("ReleaseMaster-0.1.150.msi", order.File);
        Assert.Equal("admin", order.User);
        Assert.Equal(UpdateHelperPaths.LogFile(Root, "0.1.150"), launcher.LogPath("0.1.150"));
    }

    [Fact]
    public void Startet_der_Helfer_nicht_bleibt_kein_Auftrag_liegen()
    {
        var launcher = new HelperLauncher(Data, Root, () => throw new UpdateException("Dienst fehlt"));
        var setup = Path.Combine(Data, "updates", "ReleaseMaster-0.1.150.msi");
        File.WriteAllText(setup, "x");
        Assert.Throws<UpdateException>(() => launcher.Launch(setup, "{}", "admin"));
        Assert.False(File.Exists(UpdateHelperPaths.OrderFile(Data)));
    }
}
