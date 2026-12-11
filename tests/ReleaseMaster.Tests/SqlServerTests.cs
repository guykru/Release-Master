using Microsoft.Extensions.Configuration;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using ReleaseMaster.Data;
using ReleaseMaster.Setup;

namespace ReleaseMaster.Tests;

/// <summary>Läuft nur, wenn RM_TEST_SQLSERVER auf einen SQL Server zeigt (in CI ein Container).</summary>
public sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute()
    {
        if (!AppFactory.OnSqlServer) Skip = "Kein SQL Server (RM_TEST_SQLSERVER) angegeben.";
    }
}

/// <summary>Übersetzung des gemeinsamen SQL-Stils für SQL Server (ohne Server).</summary>
public sealed class SqlServerDialectTests
{
    [Theory]
    [InlineData("SELECT x FROM t WHERE a=$a AND b=$b", "SELECT x FROM t WHERE a=@a AND b=@b")]
    [InlineData("SELECT id FROM t ORDER BY id DESC LIMIT 1", "SELECT id FROM t ORDER BY id DESC OFFSET 0 ROWS FETCH NEXT 1 ROWS ONLY")]
    [InlineData("SELECT 1 FROM users LIMIT 1", "SELECT 1 FROM users ORDER BY (SELECT NULL) OFFSET 0 ROWS FETCH NEXT 1 ROWS ONLY")]
    [InlineData("SELECT (SELECT h FROM a ORDER BY id DESC LIMIT 1), x FROM b", "SELECT (SELECT h FROM a ORDER BY id DESC OFFSET 0 ROWS FETCH NEXT 1 ROWS ONLY), x FROM b")]
    [InlineData("SELECT a FROM t ORDER BY a LIMIT $c", "SELECT a FROM t ORDER BY a OFFSET 0 ROWS FETCH NEXT @c ROWS ONLY")]
    [InlineData("SELECT name || ' (' || customer || ')' FROM t", "SELECT name + ' (' + customer + ')' FROM t")]
    [InlineData("SELECT COUNT(*) FROM t", "SELECT COUNT_BIG(*) FROM t")]
    [InlineData("SELECT user, key, c.file FROM t WHERE rollback=''", "SELECT [user], [key], c.[file] FROM t WHERE [rollback]=''")]
    [InlineData("CREATE TABLE x(k TEXT PRIMARY KEY)", "CREATE TABLE x(k TEXT PRIMARY KEY)")]
    [InlineData("WHERE name=$a COLLATE NOCASE", "WHERE name=@a COLLATE Latin1_General_100_CI_AS_SC")]
    [InlineData("WHERE s='Prüfung'", "WHERE s=N'Prüfung'")]
    [InlineData("WHERE s='it''s $a || user LIMIT 1'", "WHERE s='it''s $a || user LIMIT 1'")]
    [InlineData("ORDER BY length(name) DESC", "ORDER BY LEN(name) DESC")]
    [InlineData("SELECT [user] FROM t", "SELECT [user] FROM t")]
    public void Uebersetzung(string sqlite, string sqlServer) => Assert.Equal(sqlServer, SqlServerDialect.Convert(sqlite));

    [Fact]
    public void Upsert_und_InsertIgnore_ohne_Konfliktklausel()
    {
        var d = new SqlServerDialect();
        Assert.Equal("UPDATE settings WITH (UPDLOCK, HOLDLOCK) SET value=$b WHERE key=$a; IF @@ROWCOUNT = 0 INSERT INTO settings(key, value) VALUES($a,$b);",
            d.Upsert("settings", ["key"], ["key", "value"]));
        Assert.Equal("IF NOT EXISTS (SELECT 1 FROM authors WITH (UPDLOCK, HOLDLOCK) WHERE release_id=$a AND user=$c) INSERT INTO authors(release_id, entry_id, user) VALUES($a,$b,$c);",
            d.InsertIgnore("authors", ["release_id", "user"], ["release_id", "entry_id", "user"]));
    }

    [Theory]
    [InlineData("sqlhost.bank.local", "sqlhost.bank.local", 1433)]
    [InlineData("sqlhost,14330", "sqlhost", 14330)]
    [InlineData(@"sqlhost\RELEASE", "sqlhost", null)]
    [InlineData(@"sqlhost\RELEASE,1500", "sqlhost", 1500)]
    [InlineData("tcp:sqlhost,1433", "sqlhost", 1433)]
    public void Server_und_Port(string server, string host, int? port) => Assert.Equal((host, port), DbCheck.SplitServer(server));

    [Theory]
    [InlineData("sqlhost.bank.local", true)]
    [InlineData(@"sqlhost\RELEASE,1433", true)]
    [InlineData("sql host", false)]
    [InlineData("sqlhost;Trusted_Connection=yes", false)]
    [InlineData("https://sqlhost", false)]
    public void Servername_wird_geprueft(string server, bool ok) => Assert.Equal(ok, DbSettings.ValidServer(server));

    [Fact]
    public void Verbindung_verschluesselt_und_prueft_Zertifikat_als_Vorgabe()
    {
        var cs = new SqlConnectionStringBuilder(new DbSettings { Kind = DbKind.SqlServer, Server = "sqlhost.bank.local" }.SqlServerConnectionString());
        Assert.Equal(SqlConnectionEncryptOption.Mandatory, cs.Encrypt);
        Assert.False(cs.TrustServerCertificate);
        Assert.True(cs.IntegratedSecurity);
        Assert.Equal("ReleaseMaster", cs.InitialCatalog);
    }

    [Fact]
    public void Beschreibung_nennt_kein_Passwort()
    {
        var s = new DbSettings { Kind = DbKind.SqlServer, Server = "sqlhost", Auth = "Sql", User = "relmaster", Password = "Geheim-123!" };
        Assert.DoesNotContain("Geheim", s.Describe());
        Assert.Contains("relmaster", s.Describe());
    }
}

/// <summary>Einrichtung per configure: Abschnitt Database, Passwort nur verschlüsselt.</summary>
public sealed class DatabaseConfigureTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rm-dbcfg-" + Guid.NewGuid().ToString("N"));
    public DatabaseConfigureTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private void Apply(params string[] args) => ConfigureCommand.Apply(SetupOptions.Parse(args), _dir, _ => false, "srv01.bank.local");
    private JsonNode Config() => JsonNode.Parse(File.ReadAllText(AppConfig.PathIn(_dir)))!;

    /// <summary>Nur aus config.json (ohne Umgebung: andere Tests setzen dort Database__Provider).</summary>
    private DbSettings FromFile()
    {
        var b = new ConfigurationBuilder();
        AppConfig.AddTo(b, AppConfig.PathIn(_dir));
        return DbConfig.Load(b.Build(), _dir);
    }

    [Fact]
    public void Ohne_Angabe_bleibt_SQLite()
    {
        Apply("--mode", "Server", "--auth", "Local");
        Assert.Null(Config()["Database"]);
        Assert.Equal(DbKind.Sqlite, FromFile().Kind);
    }

    [Fact]
    public void Windows_Anmeldung_ohne_Passwort()
    {
        Apply("--mode", "Server", "--auth", "Local", "--db", "SqlServer", "--db-server", @"sqlhost.bank.local\RELEASE,1433");
        var db = Config()["Database"]!;
        Assert.Equal("SqlServer", (string?)db["Provider"]);
        Assert.Equal("ReleaseMaster", (string?)db["Name"]);
        Assert.Equal("Windows", (string?)db["Auth"]);
        Assert.Equal("Mandatory", (string?)db["Encrypt"]);
        var s = FromFile();
        Assert.Equal(DbKind.SqlServer, s.Kind);
        Assert.Equal(@"sqlhost.bank.local\RELEASE,1433", s.Server);
    }

    [Fact]
    public void SQL_Login_speichert_Passwort_nur_verschluesselt()
    {
        Apply("--mode", "Server", "--auth", "Local", "--db", "SqlServer", "--db-server", "sqlhost", "--db-auth", "Sql",
            "--db-user", "relmaster", "--db-password", "Sehr-Geheim-42!");
        var text = File.ReadAllText(AppConfig.PathIn(_dir));
        Assert.DoesNotContain("Sehr-Geheim", text);
        Assert.NotNull(Config()["Database"]!["PasswordProtected"]);
        Assert.Equal("Sehr-Geheim-42!", FromFile().Password);

        // Ein Update ohne Angaben ändert nichts, ein Wechsel auf Windows-Anmeldung entfernt das Passwort.
        Apply("--db-auth", "Windows");
        Assert.Null(Config()["Database"]!["PasswordProtected"]);
        Assert.Null(Config()["Database"]!["User"]);
    }

    [Fact]
    public void SQL_Login_ohne_Passwort_wird_abgewiesen() =>
        Assert.Throws<SetupException>(() => Apply("--db", "SqlServer", "--db-server", "sqlhost", "--db-auth", "Sql", "--db-user", "x"));

    [Fact]
    public void SQL_Server_ohne_Server_wird_abgewiesen() =>
        Assert.Throws<SetupException>(() => Apply("--db", "SqlServer"));

    [Theory]
    [InlineData("--db-server", "sqlhost;Encrypt=false")]
    [InlineData("--db-name", "Release Master")]
    [InlineData("--db-auth", "Kerberos")]
    [InlineData("--db-encrypt", "Optional")]
    [InlineData("--db", "Oracle")]
    public void Ungueltige_Angaben_werden_abgewiesen(string key, string value) =>
        Assert.Throws<SetupException>(() => SetupOptions.Parse([key, value]));

    [Fact]
    public void Zurueck_auf_lokal()
    {
        Apply("--db", "SqlServer", "--db-server", "sqlhost");
        Apply("--db", "Sqlite");
        Assert.Equal(DbKind.Sqlite, FromFile().Kind);
    }

    [Fact]
    public void Passwort_aus_Secret_Datei()
    {
        var secret = Path.Combine(_dir, "pw.txt");
        File.WriteAllText(secret, "Aus-Datei-7\n");
        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:Provider"] = "SqlServer", ["Database:Server"] = "sqlhost", ["Database:Auth"] = "Sql", ["Database:User"] = "relmaster",
            ["Database:Password_FILE"] = secret,
        }).Build();
        var withSecret = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddConfiguration(config).AddInMemoryCollection(SecretFiles.Read(config)).Build();
        Assert.Equal("Aus-Datei-7", DbConfig.Load(withSecret, _dir).Password);
    }
}

/// <summary>Gegen einen echten SQL Server: Schema gleich wie SQLite, Sicherung und Umzug mit gleichen IDs und gültigen Ketten.</summary>
public sealed class SqlServerIntegrationTests
{
    [SqlServerFact]
    public void Schema_hat_dieselben_Tabellen_und_Spalten_wie_SQLite()
    {
        using var app = new AppFactory();
        var sqlite = Path.Combine(Path.GetTempPath(), "rm-parity-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            new Db(sqlite, pooling: false).Init();
            using var lite = new SqliteConnection($"Data Source={sqlite};Pooling=False");
            lite.Open();
            var expected = DbCopy.Tables(lite).SelectMany(t => t.Columns.Select(c => $"{t.Table}.{c}")).Order().ToList();
            var actual = app.OpenDb().Query(
                "SELECT t.name, c.name FROM sys.tables t JOIN sys.columns c ON c.object_id=t.object_id WHERE t.is_ms_shipped=0",
                r => $"{r.GetString(0)}.{r.GetString(1)}").Order().ToList();
            Assert.Equal(expected, actual);
        }
        finally { File.Delete(sqlite); }
    }

    [SqlServerFact]
    public async Task Schnappschuss_und_Wiederherstellen_behalten_IDs_und_Ketten()
    {
        using var source = new AppFactory();
        var (rid, _) = await Flow.SealedRelease(source, "Kopie 1");
        var db = source.OpenDb();
        var file = Path.Combine(Path.GetTempPath(), "rm-snap-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            db.SnapshotTo(file);
            var copy = new Db(file, pooling: false);
            Assert.True(copy.VerifyAudit().Ok);
            Assert.Equal(db.Query("SELECT COUNT(*) FROM audit", r => r.GetInt64(0)), copy.Query("SELECT COUNT(*) FROM audit", r => r.GetInt64(0)));
            Assert.Equal([rid], copy.Query("SELECT release_id FROM seals", r => r.GetInt64(0)));

            using var target = new AppFactory();
            var tdb = target.OpenDb();
            tdb.ReplaceFrom(file);
            Assert.True(tdb.VerifyAudit().Ok);
            Assert.Equal([rid], tdb.Query("SELECT id FROM releases WHERE name='Kopie 1'", r => r.GetInt64(0)));
            // Schutz ist nach dem Ersetzen wieder aktiv, und neue Zeilen bekommen neue IDs.
            Assert.ThrowsAny<System.Data.Common.DbException>(() => target.Sql("DELETE FROM audit"));
            var next = tdb.Write(tx => tx.Insert("INSERT INTO releases(name, customer, version, status, planned) VALUES($a,'','v0.1','Entwurf','')", "Neu"));
            Assert.True(next > rid);
        }
        finally { SqliteConnection.ClearAllPools(); File.Delete(file); }
    }

    [SqlServerFact]
    public void Verbindungstest_meldet_Schritte_und_fehlendes_Login()
    {
        using var app = new AppFactory();
        var b = new SqlConnectionStringBuilder(app.SqlServerConnection);
        var ok = DbCheck.Run(new DbSettings
        {
            Kind = DbKind.SqlServer, Server = b.DataSource, Database = b.InitialCatalog, Auth = "Sql",
            User = b.UserID, Password = b.Password, TrustServerCertificate = true,
        });
        Assert.All(ok, s => Assert.True(s.Ok, s.Name + ": " + s.Detail));
        Assert.Contains(ok, s => s.Name == "Zertifikat" && s.Warning);
        Assert.Contains(ok, s => s.Name == "Datenbank" && s.Detail.Contains("Schema"));

        var wrong = DbCheck.Run(new DbSettings
        {
            Kind = DbKind.SqlServer, Server = b.DataSource, Database = b.InitialCatalog, Auth = "Sql",
            User = b.UserID, Password = "falsch", TrustServerCertificate = true,
        });
        Assert.False(wrong[^1].Ok);
        Assert.Equal("Anmeldung", wrong[^1].Name);
        Assert.Contains("Passwort", wrong[^1].Hint);
    }

    [SqlServerFact]
    public void Fremde_Datenbank_wird_nicht_angefasst()
    {
        var cs = TestSqlServer.CreateDatabase(AppFactory.SqlServerMaster!);
        try
        {
            using (var c = new SqlConnection(cs)) { c.Open(); using var cmd = c.CreateCommand(); cmd.CommandText = "CREATE TABLE fremd(id INT)"; cmd.ExecuteNonQuery(); }
            var db = new Db(new DbSettings { Kind = DbKind.SqlServer, ConnectionString = cs }, pooling: false);
            var e = Assert.Throws<InvalidOperationException>(db.Init);
            Assert.Contains("nicht leer", e.Message);
        }
        finally { TestSqlServer.DropDatabase(AppFactory.SqlServerMaster!, cs); }
    }
}
