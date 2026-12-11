using System.Text.Json.Nodes;
using ReleaseMaster.Data;
using ReleaseMaster.Setup;

namespace ReleaseMaster.Tests;

/// <summary>Umzug der lokalen Datenbank auf SQL Server (db-umzug) und eigenes Dienstkonto (gMSA) im Setup.</summary>
public sealed class DbMoveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rm-move-" + Guid.NewGuid().ToString("N"));
    public DbMoveTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private string LocalFile => Path.Combine(_dir, DbSettings.SqliteFileName);

    private int Move(string input, out string output, params string[] args)
    {
        var w = new StringWriter();
        var code = DbMoveCommand.Run(args, _dir, new StringReader(input), w);
        output = w.ToString();
        return code;
    }

    /// <summary>Lokale Datenbank mit Benutzern und Audit-Kette.</summary>
    private void CreateLocal()
    {
        var db = new Db(LocalFile, pooling: false);
        db.Init();
        db.Write(tx =>
        {
            tx.Exec("INSERT INTO users(login, display, roles) VALUES($a, $b, $c)", "anna", "Anna Muster", "Administrator");
            tx.Exec("INSERT INTO users(login, display, roles) VALUES($a, $b, $c)", "ueli", "Üeli Zürcher", "Autor");
            for (var i = 0; i < 5; i++) tx.Audit("anna", "Test", $"Eintrag {i} mit Umlauten äöü");
            return 0;
        });
    }

    private void UseSqlServer(string connection) => File.WriteAllText(AppConfig.PathIn(_dir), new JsonObject
    {
        ["Database"] = new JsonObject { ["Provider"] = "SqlServer", ["ConnectionString"] = connection },
    }.ToJsonString());

    [Fact]
    public void Ohne_eingetragenen_SQL_Server_wird_nichts_gemacht()
    {
        CreateLocal();
        Assert.Equal(2, Move("", out var output));
        Assert.Contains("configure --db SqlServer", output);
    }

    [SqlServerFact]
    public void Umzug_uebernimmt_Daten_und_Ketten_und_nur_in_leere_Datenbank()
    {
        CreateLocal();
        var cs = TestSqlServer.CreateDatabase(AppFactory.SqlServerMaster!);
        try
        {
            UseSqlServer(cs);
            // Ohne Bestätigung bleibt alles, wie es ist.
            Assert.Equal(1, Move("nein\n", out var aborted));
            Assert.Contains("Abgebrochen", aborted);

            Assert.Equal(0, Move("UMZIEHEN\n", out var output));
            Assert.Contains("Umgezogen", output);

            var target = new Db(new DbSettings { Kind = DbKind.SqlServer, ConnectionString = cs }, pooling: false);
            var check = target.VerifyAudit();
            Assert.True(check.Ok);
            Assert.Equal(6, check.Count); // 5 lokal + «Datenbank umgezogen»
            Assert.Equal(["anna", "ueli"], target.Query("SELECT login FROM users ORDER BY login", r => r.GetString(0)));
            Assert.Equal("Üeli Zürcher", target.Query("SELECT display FROM users WHERE login='ueli'", r => r.GetString(0)).Single());
            Assert.Equal("Datenbank umgezogen", target.Query("SELECT action FROM audit ORDER BY id DESC LIMIT 1", r => r.GetString(0)).Single());
            // Die lokale Datei bleibt als Rückweg.
            Assert.True(File.Exists(LocalFile));

            // Ein zweiter Umzug würde Daten überschreiben: abgelehnt.
            Assert.Equal(1, Move("", out var again, "--yes"));
            Assert.Contains("schon Daten", again);
        }
        finally { TestSqlServer.DropDatabase(AppFactory.SqlServerMaster!, cs); }
    }

    [SqlServerFact]
    public void Unterbrochene_Audit_Kette_wird_nicht_umgezogen()
    {
        CreateLocal();
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={LocalFile};Pooling=false"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DROP TRIGGER IF EXISTS audit_no_update; UPDATE audit SET detail='verändert' WHERE id=2;";
            cmd.ExecuteNonQuery();
        }
        var cs = TestSqlServer.CreateDatabase(AppFactory.SqlServerMaster!);
        try
        {
            UseSqlServer(cs);
            Assert.Equal(1, Move("", out var output, "--yes"));
            Assert.Contains("nicht lückenlos", output);
            var target = new Db(new DbSettings { Kind = DbKind.SqlServer, ConnectionString = cs }, pooling: false);
            Assert.Equal(0L, target.Query("SELECT COUNT(*) FROM users", r => r.GetInt64(0)).Single());
        }
        finally { TestSqlServer.DropDatabase(AppFactory.SqlServerMaster!, cs); }
    }

    [Theory]
    [InlineData(@"BANK\svc-relmaster$", true)]
    [InlineData(@"bank.local\svc_rm$", true)]
    [InlineData(@"BANK\svc-relmaster", false)]        // ohne $ kein gMSA
    [InlineData(@"BANK\viel-zu-langer-name$", false)]
    [InlineData(@"svc-relmaster$", false)]
    [InlineData(@"BANK\a b$", false)]
    public void Dienstkonto_nur_als_gMSA(string account, bool ok)
    {
        if (ok) Assert.Equal(account, SetupOptions.Parse(["--service-account", account]).ServiceAccount);
        else Assert.Throws<SetupException>(() => SetupOptions.Parse(["--service-account", account]));
    }

    [Fact]
    public void Dienstkonto_steht_in_der_Konfiguration_und_Standard_nimmt_es_weg()
    {
        ConfigureCommand.Apply(SetupOptions.Parse(["--mode", "Server", "--auth", "Local", "--service-account", @"BANK\svc-relmaster$"]), _dir, _ => false, "srv01.bank.local");
        Assert.Equal(@"BANK\svc-relmaster$", ConfigureCommand.ConfiguredServiceAccount(_dir));
        // Ein Update ohne Angabe lässt es stehen.
        ConfigureCommand.Apply(SetupOptions.Parse(["--port", "8443"]), _dir, _ => false, "srv01.bank.local");
        Assert.Equal(@"BANK\svc-relmaster$", ConfigureCommand.ConfiguredServiceAccount(_dir));
        ConfigureCommand.Apply(SetupOptions.Parse(["--service-account", "Standard"]), _dir, _ => false, "srv01.bank.local");
        Assert.Null(ConfigureCommand.ConfiguredServiceAccount(_dir));
    }
}

public sealed class DatabaseInfoApiTests
{
    [Fact]
    public async Task Sicherungsseite_nennt_die_Datenbank()
    {
        using var app = new AppFactory();
        var s = System.Text.Json.Nodes.JsonNode.Parse(await app.Admin().GetStringAsync("/api/backup/settings"))!;
        Assert.Equal(AppFactory.OnSqlServer ? "SqlServer" : "Sqlite", (string?)s["database"]!["kind"]);
        Assert.False(string.IsNullOrEmpty((string?)s["database"]!["describe"]));
    }
}
