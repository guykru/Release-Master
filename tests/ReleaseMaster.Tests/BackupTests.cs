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
        _a.Sql("DROP TABLE backup_runs; PRAGMA user_version = 2");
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

        var cfg = JsonNode.Parse(File.ReadAllText(AppConfig.PathIn(_b.Dir)))!;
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
