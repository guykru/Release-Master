using System.IO.Compression;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using ReleaseMaster.Backup;
using ReleaseMaster.Setup;

namespace ReleaseMaster.Tests;

/// <summary>Ein Datenverzeichnis mit Datenbank, so wie es der Dienst anlegt.</summary>
public sealed class TempData : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "rm-bak-" + Guid.NewGuid().ToString("N"));
    public Db Db { get; }

    public TempData()
    {
        Directory.CreateDirectory(Dir);
        Db = new Db(Path.Combine(Dir, "releasemaster.db"), pooling: false);
        Db.Init();
    }

    public void AddRelease(string name) => Db.Write(tx =>
    {
        tx.Exec("INSERT INTO releases(name, customer, version, status, planned) VALUES($a,'Bank','1','Entwurf','2026-12-15')", name);
        tx.Audit("admin", "Release angelegt", name);
        return 0;
    });

    public void AddUser(string login) => Db.Write(tx => tx.Exec("INSERT INTO users(login, display, roles) VALUES($a,$a,'Administrator')", login));

    public List<string> Releases() => Db.Query("SELECT name FROM releases ORDER BY id", r => r.GetString(0));

    public void Sql(string sql)
    {
        using var c = new SqliteConnection($"Data Source={Db.Path};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose() { try { Directory.Delete(Dir, true); } catch (IOException) { } }
}

public sealed class BackupTests : IDisposable
{
    private const string Pw = "sicherungs-passwort";
    private readonly TempData _a = new(), _b = new();

    public void Dispose() { _a.Dispose(); _b.Dispose(); }

    private string MakeBackup(TempData d, string? password = Pw)
    {
        var file = Path.Combine(d.Dir, "test.rmbackup");
        using (var f = File.Create(file)) Backups.Create(d.Db, d.Dir, f, password);
        return file;
    }

    private BackupPreview CheckFile(string file, TempData target, string? password = Pw)
    {
        using var f = File.OpenRead(file);
        return Backups.Check(f, password, Backups.WorkDir(target.Dir));
    }

    [Fact]
    public void Sichern_und_pruefen_zeigt_Inhalt()
    {
        _a.AddRelease("R1"); _a.AddRelease("R2"); _a.AddUser("anna");
        var p = CheckFile(MakeBackup(_a), _b);
        Assert.Equal(2, p.Releases);
        Assert.Equal(1, p.Users);
        Assert.Equal(2, p.AuditEntries);
        Assert.Equal(Environment.MachineName, p.Machine);
        Assert.True(File.Exists(p.DbPath));
    }

    [Fact]
    public void Sicherung_aus_der_Zeit_einer_Demo_schaltet_die_Demo_nicht_ein()
    {
        _a.Db.Write(tx => { tx.SetMeta(DemoMode.ActiveKey, "2026-12-11T10:00:00Z"); tx.SetMeta(DemoMode.ByKey, "chefin"); return 0; });
        var p = CheckFile(MakeBackup(_a), _b);
        Backups.Restore(_b.Db, _b.Dir, p, "admin");
        Assert.Null(new DemoMode(_b.Db, _b.Dir).Started());
        Assert.True(_b.Db.VerifyAudit().Ok);
    }

    [Fact]
    public void Wiederherstellen_ersetzt_Daten_und_haelt_Kette()
    {
        _a.AddRelease("Aus Sicherung");
        var file = MakeBackup(_a);
        _b.AddRelease("Wird ersetzt");
        var p = CheckFile(file, _b);
        var safety = Backups.Restore(_b.Db, _b.Dir, p, "admin");

        Assert.Equal(["Aus Sicherung"], _b.Releases());
        Assert.True(_b.Db.VerifyAudit().Ok);
        var last = _b.Db.Query("SELECT action, detail FROM audit ORDER BY id DESC LIMIT 1", r => (r.GetString(0), r.GetString(1))).Single();
        Assert.Equal("Sicherung wiederhergestellt", last.Item1);
        Assert.Contains(Path.GetFileName(safety), last.Item2);

        // Die Sicherheitskopie enthält den vorherigen Stand.
        var back = CheckFile(safety, _a, null);
        Assert.Equal(1, back.Releases);
        Assert.False(File.Exists(p.DbPath));
    }

    [Fact]
    public void Unverschluesselte_Sicherung_geht_auch()
    {
        _a.AddRelease("R1");
        Assert.Equal(1, CheckFile(MakeBackup(_a, null), _b, null).Releases);
    }

    [Fact]
    public void Sicherung_aus_neuerer_Version_wird_abgelehnt()
    {
        _a.Sql($"PRAGMA user_version = {Db.SchemaVersion + 1}");
        var e = Assert.Throws<BackupException>(() => CheckFile(MakeBackup(_a), _b));
        Assert.Contains("neueren Version", e.Message);
    }

    [Fact]
    public void Sicherung_aus_aelterer_Version_wird_angepasst()
    {
        _a.AddRelease("Alt");
        _a.Sql("DROP TABLE backup_runs");
        var p = CheckFile(MakeBackup(_a), _b);
        Backups.Restore(_b.Db, _b.Dir, p, "admin");
        Assert.Equal(["Alt"], _b.Releases());
        Assert.Equal(0, _b.Db.Query("SELECT COUNT(*) FROM backup_runs", r => r.GetInt32(0)).Single());
    }

    [Fact]
    public void Gebrochene_Audit_Kette_wird_abgelehnt()
    {
        _a.AddRelease("R1"); _a.AddRelease("R2");
        _a.Sql("DROP TRIGGER audit_no_update; UPDATE audit SET detail='gefälscht' WHERE id=1");
        var e = Assert.Throws<BackupException>(() => CheckFile(MakeBackup(_a), _b));
        Assert.Contains("Audit", e.Message);
    }

    [Fact]
    public void Fremder_Trigger_in_der_Sicherung_wird_abgelehnt()
    {
        _a.AddRelease("R1");
        _a.Sql("CREATE TRIGGER boese AFTER INSERT ON audit BEGIN UPDATE users SET roles='Administrator'; END");
        var e = Assert.Throws<BackupException>(() => CheckFile(MakeBackup(_a), _b));
        Assert.Contains("Aufbau", e.Message);
    }

    [Fact]
    public void Fehlende_Sperre_in_der_Sicherung_wird_abgelehnt()
    {
        _a.Sql("DROP TRIGGER seals_no_delete");
        Assert.Throws<BackupException>(() => CheckFile(MakeBackup(_a), _b));
    }

    [Fact]
    public void Gebrochene_Siegelkette_wird_abgelehnt()
    {
        _a.AddRelease("R1");
        _a.Sql("INSERT INTO seals(release_id, version, ts, approved_by, content, hash, prev_hash) VALUES(1,'v1.0','t','x','{}','FALSCH','')");
        var e = Assert.Throws<BackupException>(() => CheckFile(MakeBackup(_a), _b));
        Assert.Contains("versiegelten Fassungen", e.Message);
    }

    [Fact]
    public void Gepruefte_Kopie_wird_bei_Fehler_entfernt()
    {
        _a.Sql("CREATE TABLE extra(x)");
        Assert.Throws<BackupException>(() => CheckFile(MakeBackup(_a), _b));
        Assert.Empty(Directory.GetFiles(Backups.WorkDir(_b.Dir)));
    }

    [Fact]
    public void Falsches_Passwort_laesst_Stand_unveraendert()
    {
        _a.AddRelease("A");
        var file = MakeBackup(_a);
        _b.AddRelease("B");
        Assert.Throws<BackupException>(() => CheckFile(file, _b, "ein-falsches-passwort"));
        Assert.Equal(["B"], _b.Releases());
    }

    [Fact]
    public void Einstellungen_Anmeldung_kommt_mit_Netzwerk_bleibt()
    {
        File.WriteAllText(AppConfig.PathIn(_a.Dir), """
            {"Server":{"Mode":"Server","Port":443},"Https":{"CertificateThumbprint":"AA"},
             "Auth":{"Mode":"Oidc","Oidc":{"ClientSecret":"s3cret"}},"General":{"Company":"Alt AG"}}
            """);
        File.WriteAllText(AppConfig.PathIn(_b.Dir), """{"Server":{"Mode":"Server","Port":8443},"Https":{"CertificateThumbprint":"BB"},"Auth":{"Mode":"Local"}}""");
        var p = CheckFile(MakeBackup(_a), _b);
        Assert.DoesNotContain("Https", p.SettingsJson);
        Backups.Restore(_b.Db, _b.Dir, p, "admin");

        // config.json bleibt unverändert (der Dienst kann sie nicht schreiben); es gilt der zusammengeführte Stand.
        Assert.Contains("\"Local\"", File.ReadAllText(AppConfig.PathIn(_b.Dir)));
        var cfg = AppConfig.ReadMerged(_b.Dir);
        Assert.Equal("Oidc", (string?)cfg["Auth"]!["Mode"]);
        Assert.Equal("s3cret", (string?)cfg["Auth"]!["Oidc"]!["ClientSecret"]);
        Assert.Equal("Alt AG", (string?)cfg["General"]!["Company"]);
        Assert.Equal(8443, (int)cfg["Server"]!["Port"]!);
        Assert.Equal("BB", (string?)cfg["Https"]!["CertificateThumbprint"]);
    }

    [Fact]
    public void Manipulierte_Datenbank_in_der_Sicherung_wird_erkannt()
    {
        _a.AddRelease("R1");
        var file = MakeBackup(_a, null);
        // ZIP auspacken, Datenbank austauschen, wieder einpacken: der Prüfwert im Manifest stimmt nicht mehr.
        var zip = new MemoryStream();
        using (var f = File.OpenRead(file)) BackupFile.Read(f, zip, null);
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Update, true))
        {
            archive.GetEntry("releasemaster.db")!.Delete();
            using var w = archive.CreateEntry("releasemaster.db").Open();
            w.Write(File.ReadAllBytes(_b.Db.Path));
        }
        zip.Position = 0;
        using (var f = File.Create(file)) BackupFile.Write(zip, f, null);
        Assert.Throws<BackupException>(() => CheckFile(file, _b, null));
    }
}

public sealed class BackupSchedulerTests : IDisposable
{
    private readonly TempData _d = new();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "rm-ziel-" + Guid.NewGuid().ToString("N"));

    public BackupSchedulerTests() => Directory.CreateDirectory(_folder);
    public void Dispose() { _d.Dispose(); try { Directory.Delete(_folder, true); } catch (IOException) { } }

    private BackupSettings S(bool encrypt = true, string? folder = null, int keep = 30) =>
        new(true, folder ?? _folder, new TimeOnly(2, 0), keep, encrypt, encrypt ? "nacht-passwort-123" : null);

    [Fact]
    public void Faellig_erst_nach_der_Uhrzeit_und_einmal_pro_Tag()
    {
        var day = new DateTime(2026, 12, 8);
        Assert.False(BackupScheduler.Due(S(), day.AddHours(1).AddMinutes(59), null, null));
        Assert.True(BackupScheduler.Due(S(), day.AddHours(2), null, null));
        Assert.False(BackupScheduler.Due(S(), day.AddHours(5), day.AddHours(2), day.AddHours(2)));
        Assert.True(BackupScheduler.Due(S(), day.AddDays(1).AddHours(2), day.AddHours(2), day.AddHours(2)));
        Assert.False(BackupScheduler.Due(S() with { Enabled = false }, day.AddHours(3), null, null));
    }

    [Fact]
    public void Nach_Fehler_stuendlich_neuer_Versuch()
    {
        var day = new DateTime(2026, 12, 8);
        Assert.False(BackupScheduler.Due(S(), day.AddHours(2).AddMinutes(30), day.AddDays(-1).AddHours(2), day.AddHours(2)));
        Assert.True(BackupScheduler.Due(S(), day.AddHours(3), day.AddDays(-1).AddHours(2), day.AddHours(2)));
    }

    [Fact]
    public void Lauf_schreibt_gepruefte_Datei_und_Protokoll()
    {
        _d.AddRelease("R1");
        var run = BackupScheduler.RunNow(_d.Db, _d.Dir, S(), new DateTime(2026, 12, 8, 2, 0, 0));
        Assert.True(run.Ok, run.Message);
        Assert.Equal(Path.Combine(_folder, $"ReleaseMaster_{Environment.MachineName}_2026-12-08_0200.rmbackup"), run.File);
        Assert.True(File.Exists(run.File));
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
        using (var f = File.OpenRead(run.File)) Assert.True(BackupFile.IsEncrypted(f));
        Assert.Equal(1, _d.Db.Query("SELECT COUNT(*) FROM backup_runs WHERE ok=1", r => r.GetInt32(0)).Single());
        Assert.Contains(_d.Db.Query("SELECT action FROM audit", r => r.GetString(0)), a => a == "Sicherung erstellt");
    }

    [Fact]
    public void Verschluesselung_ohne_Passwort_schlaegt_fehl_statt_offen_zu_sichern()
    {
        var run = BackupScheduler.RunNow(_d.Db, _d.Dir, S() with { Password = null }, DateTime.Now);
        Assert.False(run.Ok);
        Assert.Contains("Passwort", run.Message);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void Unerreichbarer_Ordner_wird_protokolliert()
    {
        var bad = Path.Combine(_folder, "datei-statt-ordner");
        File.WriteAllText(bad, "x");
        var run = BackupScheduler.RunNow(_d.Db, _d.Dir, S(folder: bad), DateTime.Now);
        Assert.False(run.Ok);
        Assert.Equal(1, _d.Db.Query("SELECT COUNT(*) FROM backup_runs WHERE ok=0", r => r.GetInt32(0)).Single());
        Assert.NotNull(BackupScheduler.TestFolder(bad));
        Assert.Null(BackupScheduler.TestFolder(_folder));
    }

    [Fact]
    public void Aufraeumen_behaelt_die_neuesten_und_fremde_Dateien()
    {
        for (var i = 1; i <= 5; i++) File.WriteAllText(Path.Combine(_folder, $"ReleaseMaster_SRV1_2026-12-0{i}_0200.rmbackup"), "x");
        File.WriteAllText(Path.Combine(_folder, "ReleaseMaster_SRV2_2026-12-01_0200.rmbackup"), "x");
        File.WriteAllText(Path.Combine(_folder, "fremd.txt"), "x");
        File.WriteAllText(Path.Combine(_folder, "Anderes.rmbackup"), "x");
        Backups.Prune(_folder, "ReleaseMaster_SRV1_", 2);
        var left = Directory.GetFiles(_folder).Select(f => Path.GetFileName(f)!).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(["Anderes.rmbackup", "ReleaseMaster_SRV1_2026-12-04_0200.rmbackup", "ReleaseMaster_SRV1_2026-12-05_0200.rmbackup",
            "ReleaseMaster_SRV2_2026-12-01_0200.rmbackup", "fremd.txt"], left);
    }
}

public sealed class BackupCommandTests : IDisposable
{
    private readonly TempData _a = new(), _b = new();
    public void Dispose() { _a.Dispose(); _b.Dispose(); }

    private static int Run(string dataDir, string input, params string[] args) =>
        BackupCommand.Run(args, dataDir, new StringReader(input), TextWriter.Null);

    [Fact]
    public void Sichern_und_wiederherstellen_ueber_die_Kommandozeile()
    {
        _a.AddRelease("Alt");
        var pwFile = Path.Combine(_a.Dir, "pw.txt");
        File.WriteAllText(pwFile, "kommandozeilen-passwort\n");
        var file = Path.Combine(_a.Dir, "umzug.rmbackup");
        Assert.Equal(0, Run(_a.Dir, "", "backup", file, "--password-file", pwFile));
        using (var f = File.OpenRead(file)) Assert.True(BackupFile.IsEncrypted(f));

        _b.AddRelease("Neu");
        Assert.Equal(0, Run(_b.Dir, "", "restore", file, "--password-file", pwFile, "--yes"));
        Assert.Equal(["Alt"], _b.Releases());
    }

    [Fact]
    public void Ohne_Bestaetigung_wird_nichts_ersetzt()
    {
        _a.AddRelease("Alt");
        var file = Path.Combine(_a.Dir, "x.rmbackup");
        Assert.Equal(0, Run(_a.Dir, "", "backup", file, "--no-password"));
        _b.AddRelease("Neu");
        Assert.Equal(1, Run(_b.Dir, "nein\n", "restore", file));
        Assert.Equal(["Neu"], _b.Releases());
        Assert.Equal(0, Run(_b.Dir, "WIEDERHERSTELLEN\n", "restore", file));
        Assert.Equal(["Alt"], _b.Releases());
    }

    [Fact]
    public void Fehler_geben_Rueckgabewert_ungleich_null()
    {
        Assert.Equal(1, Run(_b.Dir, "", "restore", Path.Combine(_b.Dir, "fehlt.rmbackup"), "--yes"));
        Assert.Equal(1, Run(_b.Dir, "", "backup", Path.Combine(_b.Dir, "y.rmbackup")));
        Assert.Equal(2, Run(_b.Dir, "", "backup"));
    }
}
