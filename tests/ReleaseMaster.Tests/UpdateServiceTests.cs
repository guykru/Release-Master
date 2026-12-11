using System.Net;
using System.Security.Cryptography;
using System.Text;
using ReleaseMaster.Update;

namespace ReleaseMaster.Tests;

/// <summary>Spielt GitHub: Release-Info und Dateien.</summary>
public sealed class FakeGitHub : HttpMessageHandler
{
    public Dictionary<string, byte[]> Files { get; } = new();
    public string? LatestJson { get; set; }
    public int Calls { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Calls++;
        var url = request.RequestUri!.ToString();
        if (url.EndsWith("/releases/latest") && LatestJson is not null)
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(LatestJson) });
        if (Files.TryGetValue(url, out var bytes))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}

public sealed class FakeLauncher : IUpdateLauncher
{
    public List<string> Started { get; } = new();
    public string LogDir { get; set; } = Path.GetTempPath();
    public string LogPath(string version) => Path.Combine(LogDir, $"update-{version}.log");
    public void Launch(string setupPath, string sigJson, string user) => Started.Add(setupPath);
}

public sealed class UpdateServiceTests : IDisposable
{
    private readonly TempData _d = new();
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly FakeGitHub _gh = new();
    private readonly FakeLauncher _launcher = new();

    public void Dispose() { _key.Dispose(); _d.Dispose(); }

    private UpdateService Service(string installed = "0.1.142.0", string os = "windows", string arch = "x64", string[]? keys = null)
    {
        _launcher.LogDir = _d.Dir;
        return new(_d.Db, _d.Dir, _ => new HttpClient(_gh, disposeHandler: false), _launcher,
            new UpdateEnvironment(os, arch, installed, keys ?? [_key.ExportSubjectPublicKeyInfoPem()], "guykru/Release-Master"));
    }

    /// <summary>Legt ein Release mit Setup und Signatur an. <paramref name="tamper"/> verändert die Datei nach dem Signieren.</summary>
    private void Publish(string version, string asset, bool tamper = false, bool withSig = true)
    {
        var tmp = Path.Combine(_d.Dir, "pub");
        Directory.CreateDirectory(tmp);
        var file = Path.Combine(tmp, asset);
        File.WriteAllText(file, "setup " + version);
        var sig = UpdateSignature.Sign(file, version, _key);
        var bytes = File.ReadAllBytes(file);
        if (tamper) bytes = [.. bytes, 1];
        var baseUrl = $"https://github.com/guykru/Release-Master/releases/download/v{version}/";
        _gh.Files[baseUrl + asset] = bytes;
        if (withSig) _gh.Files[baseUrl + asset + ".sig"] = Encoding.UTF8.GetBytes(sig);
        var assets = $$"""{"name":"{{asset}}","browser_download_url":"{{baseUrl + asset}}","size":{{bytes.Length}}}""";
        if (withSig) assets += $$""",{"name":"{{asset}}.sig","browser_download_url":"{{baseUrl + asset}}.sig","size":10}""";
        _gh.LatestJson = $$"""
            {"tag_name":"v{{version}}","name":"Version {{version}}","body":"- Neu: Update-Knopf","html_url":"https://github.com/guykru/Release-Master/releases/tag/v{{version}}",
             "published_at":"2026-12-08T10:00:00Z","assets":[{{assets}}]}
            """;
    }

    private List<(bool Ok, string Message)> Runs() =>
        _d.Db.Query("SELECT ok, message FROM update_runs ORDER BY id", r => (r.GetInt64(0) == 1, r.GetString(1)));

    private List<string> Audit() => _d.Db.Query("SELECT action FROM audit ORDER BY id", r => r.GetString(0));

    [Fact]
    public async Task Suche_findet_neuere_Version_fuer_die_eigene_Plattform()
    {
        Publish("0.1.150", "ReleaseMaster-0.1.150.msi");
        var s = await Service().CheckAsync(default);
        Assert.Equal("0.1.150", s.Latest!.Version);
        Assert.True(s.Available);
        Assert.Contains("Update-Knopf", s.Latest.Notes);
    }

    [Fact]
    public async Task Suche_unter_Linux_zeigt_Version_ohne_Absturz_und_ohne_Update()
    {
        Publish("0.1.150", "ReleaseMaster-0.1.150.msi");
        var s = await Service(os: "linux").CheckAsync(default);
        Assert.Equal("0.1.150", s.Latest!.Version);
        Assert.False(s.Available);
        Assert.Null(s.Latest.AssetName);
        Assert.Contains("verfügbar", s.Message);
    }

    [Fact]
    public async Task Suche_ohne_passende_Datei_meldet_das()
    {
        Publish("0.1.150", "ReleaseMaster-0.1.150-osx-arm64.pkg");
        var s = await Service().CheckAsync(default);
        Assert.False(s.Available);
        Assert.Contains("keine Setup-Datei", s.Message);
    }

    [Fact]
    public async Task Gleiche_Version_ist_kein_Update()
    {
        Publish("0.1.142", "ReleaseMaster-0.1.142.msi");
        var s = await Service().CheckAsync(default);
        Assert.False(s.Available);
    }

    [Fact]
    public async Task Installation_sichert_prueft_und_startet_das_Setup()
    {
        Publish("0.1.150", "ReleaseMaster-0.1.150.msi");
        var svc = Service();
        await svc.CheckAsync(default);
        await svc.InstallLatestAsync("admin", default);

        var started = Assert.Single(_launcher.Started);
        Assert.Equal("ReleaseMaster-0.1.150.msi", Path.GetFileName(started));
        Assert.Single(Directory.GetFiles(Path.Combine(_d.Dir, "backups"), "Vor-Update_*.rmbackup"));
        Assert.Contains("Update gestartet", Audit());
        Assert.NotNull(svc.Pending());
    }

    [Fact]
    public async Task Veraenderte_Datei_wird_nicht_installiert()
    {
        Publish("0.1.150", "ReleaseMaster-0.1.150.msi", tamper: true);
        var svc = Service();
        await svc.CheckAsync(default);
        var e = await Assert.ThrowsAsync<UpdateException>(() => svc.InstallLatestAsync("admin", default));
        Assert.Contains("Prüfsumme", e.Message);
        Assert.Empty(_launcher.Started);
        Assert.Null(svc.Pending());
        Assert.False(Assert.Single(Runs()).Ok);
        Assert.Contains("Update abgelehnt", Audit());
    }

    [Fact]
    public async Task Ohne_Signaturdatei_kein_Update()
    {
        Publish("0.1.150", "ReleaseMaster-0.1.150.msi", withSig: false);
        var svc = Service();
        var s = await svc.CheckAsync(default);
        Assert.False(s.Available);
        await Assert.ThrowsAsync<UpdateException>(() => svc.InstallLatestAsync("admin", default));
        Assert.Empty(_launcher.Started);
    }

    [Fact]
    public async Task Ohne_vertrauten_Schluessel_kein_Update()
    {
        Publish("0.1.150", "ReleaseMaster-0.1.150.msi");
        var svc = Service(keys: []);
        await svc.CheckAsync(default);
        await Assert.ThrowsAsync<UpdateException>(() => svc.InstallLatestAsync("admin", default));
        Assert.Empty(_launcher.Started);
    }

    [Fact]
    public async Task Nur_ein_Update_gleichzeitig()
    {
        Publish("0.1.150", "ReleaseMaster-0.1.150.msi");
        var svc = Service();
        await svc.CheckAsync(default);
        await svc.InstallLatestAsync("admin", default);
        var e = await Assert.ThrowsAsync<UpdateException>(() => svc.InstallLatestAsync("admin", default));
        Assert.Contains("läuft bereits", e.Message);
    }

    [Fact]
    public async Task Nach_dem_Neustart_mit_neuer_Version_abgeschlossen()
    {
        Publish("0.1.150", "ReleaseMaster-0.1.150.msi");
        var svc = Service();
        await svc.CheckAsync(default);
        await svc.InstallLatestAsync("admin", default);

        Service(installed: "0.1.150.0").CompletePending(DateTime.UtcNow);
        Assert.Null(svc.Pending());
        Assert.True(Assert.Single(Runs()).Ok);
        Assert.Contains("Update abgeschlossen", Audit());
    }

    [Fact]
    public async Task Alte_Version_nach_Wartezeit_gilt_als_fehlgeschlagen()
    {
        Publish("0.1.150", "ReleaseMaster-0.1.150.msi");
        var svc = Service();
        await svc.CheckAsync(default);
        await svc.InstallLatestAsync("admin", default);

        svc.CompletePending(DateTime.UtcNow.AddMinutes(5));
        Assert.NotNull(svc.Pending());
        svc.CompletePending(DateTime.UtcNow.AddMinutes(31));
        Assert.Null(svc.Pending());
        Assert.False(Assert.Single(Runs()).Ok);
        Assert.Contains("Update fehlgeschlagen", Audit());
    }

    [Fact]
    public async Task Update_per_Datei()
    {
        var src = Path.Combine(_d.Dir, "ReleaseMaster-0.1.150-osx-arm64.pkg");
        File.WriteAllText(src, "pkg");
        var sig = UpdateSignature.Sign(src, "0.1.150", _key);
        await using (var f = File.OpenRead(src))
            await Service(os: "macos", arch: "arm64").InstallUploadAsync(f, sig, "admin", default);
        Assert.Equal("ReleaseMaster-0.1.150-osx-arm64.pkg", Path.GetFileName(Assert.Single(_launcher.Started)));
    }

    [Fact]
    public async Task Datei_fuer_andere_Plattform_wird_abgelehnt()
    {
        var src = Path.Combine(_d.Dir, "ReleaseMaster-0.1.150-osx-x64.pkg");
        File.WriteAllText(src, "pkg");
        var sig = UpdateSignature.Sign(src, "0.1.150", _key);
        await using var f = File.OpenRead(src);
        var e = await Assert.ThrowsAsync<UpdateException>(() => Service(os: "macos", arch: "arm64").InstallUploadAsync(f, sig, "admin", default));
        Assert.Contains("passt nicht", e.Message);
        Assert.Empty(_launcher.Started);
    }

    [Fact]
    public async Task Aeltere_Version_per_Datei_wird_abgelehnt()
    {
        var src = Path.Combine(_d.Dir, "ReleaseMaster-0.1.100.msi");
        File.WriteAllText(src, "msi");
        var sig = UpdateSignature.Sign(src, "0.1.100", _key);
        await using var f = File.OpenRead(src);
        var e = await Assert.ThrowsAsync<UpdateException>(() => Service().InstallUploadAsync(f, sig, "admin", default));
        Assert.Contains("nicht neuer", e.Message);
    }

    [Fact]
    public async Task Gefaehrlicher_Dateiname_in_der_Signatur_wird_abgelehnt()
    {
        var src = Path.Combine(_d.Dir, "ReleaseMaster-0.1.150.msi");
        File.WriteAllText(src, "msi");
        var sig = UpdateSignature.Sign(src, "0.1.150", _key).Replace("ReleaseMaster-0.1.150.msi", "../../evil.msi");
        await using var f = File.OpenRead(src);
        await Assert.ThrowsAsync<UpdateException>(() => Service().InstallUploadAsync(f, sig, "admin", default));
        Assert.False(File.Exists(Path.Combine(_d.Dir, "..", "evil.msi")));
    }

    [Fact]
    public async Task Pfad_in_der_Version_der_Signatur_wird_abgelehnt()
    {
        var src = Path.Combine(_d.Dir, "ReleaseMaster-0.1.150.msi");
        File.WriteAllText(src, "msi");
        var evilVersion = "a/../../../victim";
        var sig = UpdateSignature.Sign(src, "0.1.150", _key)
            .Replace("ReleaseMaster-0.1.150.msi", $"ReleaseMaster-{evilVersion}.msi").Replace("\"0.1.150\"", $"\"{evilVersion}\"");
        var victim = Path.GetFullPath(Path.Combine(_d.Dir, "updates", "ReleaseMaster-a", "..", "..", "..", "victim.msi"));
        await using var f = File.OpenRead(src);
        await Assert.ThrowsAsync<UpdateException>(() => Service().InstallUploadAsync(f, sig, "admin", default));
        Assert.False(File.Exists(victim));
        Assert.Empty(_launcher.Started);
    }

    [Fact]
    public async Task Abgebrochenes_Setup_wird_sofort_als_Fehler_gemeldet()
    {
        Publish("0.1.150", "ReleaseMaster-0.1.150.msi");
        var svc = Service();
        await svc.CheckAsync(default);
        var p = await svc.InstallLatestAsync("admin", default);
        File.WriteAllText(UpdateService.ExitFile(p.Log), "1603");
        svc.CompletePending(DateTime.UtcNow.AddMinutes(1));
        Assert.Null(svc.Pending());
        var run = Assert.Single(Runs());
        Assert.False(run.Ok);
        Assert.Contains("1603", run.Message);
    }

    [Fact]
    public async Task Rueckgabewert_eines_frueheren_Versuchs_zaehlt_nicht()
    {
        Publish("0.1.150", "ReleaseMaster-0.1.150.msi");
        var svc = Service();
        await svc.CheckAsync(default);
        var p = await svc.InstallLatestAsync("admin", default);
        File.WriteAllText(UpdateService.ExitFile(p.Log), "1603");
        File.SetLastWriteTimeUtc(UpdateService.ExitFile(p.Log), p.StartedUtc.AddMinutes(-10));
        svc.CompletePending(DateTime.UtcNow.AddMinutes(1));
        Assert.NotNull(svc.Pending());
    }

    [Fact]
    public async Task Ablehnung_durch_den_Helfer_wird_so_gemeldet()
    {
        Publish("0.1.150", "ReleaseMaster-0.1.150.msi");
        var svc = Service();
        await svc.CheckAsync(default);
        var p = await svc.InstallLatestAsync("admin", default);
        File.WriteAllText(UpdateService.ExitFile(p.Log), "-1");
        svc.CompletePending(DateTime.UtcNow.AddMinutes(1));
        Assert.Contains("Update-Helfer hat das Update abgelehnt", Assert.Single(Runs()).Message);
    }

    [Fact]
    public async Task Tag_mit_nur_zwei_Stellen_wird_nicht_angeboten()
    {
        Publish("0.2", "ReleaseMaster-0.2.msi");
        var s = await Service().CheckAsync(default);
        Assert.False(s.Available);
        Assert.Contains("fehlgeschlagen", s.Message);
    }
}
