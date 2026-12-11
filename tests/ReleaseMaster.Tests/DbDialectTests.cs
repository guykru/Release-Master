using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Data;

namespace ReleaseMaster.Tests;

/// <summary>Gemeinsame Bausteine für SQLite und SQL Server: Upsert, Einfügen ohne Duplikat, wörtliche Suche.</summary>
public sealed class DbDialectTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), "rm-dialect-" + Guid.NewGuid().ToString("N") + ".db");
    private readonly string? _sqlServer = AppFactory.SqlServerMaster is { } m ? TestSqlServer.CreateDatabase(m) : null;
    private readonly Db _db;

    public DbDialectTests()
    {
        _db = _sqlServer is { } cs ? new Db(new DbSettings { Kind = DbKind.SqlServer, ConnectionString = cs }, pooling: false) : new Db(_file, pooling: false);
        _db.Init();
    }

    public void Dispose()
    {
        if (_sqlServer is { } cs) TestSqlServer.DropDatabase(AppFactory.SqlServerMaster!, cs);
        try { File.Delete(_file); } catch (IOException) { }
    }

    [Fact]
    public void Upsert_fuegt_ein_und_aendert_danach()
    {
        _db.Write(tx => tx.SetSetting("X:a", "1"));
        _db.Write(tx => tx.SetSetting("X:a", "2"));
        Assert.Equal(["2"], _db.Query("SELECT value FROM settings WHERE key='X:a'", r => r.GetString(0)));
    }

    [Fact]
    public void InsertIgnore_laesst_vorhandene_Zeile_unveraendert()
    {
        var first = _db.Write(tx => tx.InsertIgnore("users", ["login"], ["login", "display", "roles"], "anna", "Anna", "Autor"));
        var second = _db.Write(tx => tx.InsertIgnore("users", ["login"], ["login", "display", "roles"], "anna", "Andere", "Admin"));
        Assert.Equal(1, first);
        Assert.Equal(0, second);
        Assert.Equal(["Anna"], _db.Query("SELECT display FROM users WHERE login='anna'", r => r.GetString(0)));
    }

    [Fact]
    public void Insert_gibt_neue_ID_zurueck()
    {
        var a = _db.Write(tx => tx.Insert("INSERT INTO calendar_events(date, title) VALUES($a,$b)", "2027-01-01", "A"));
        var b = _db.Write(tx => tx.Insert("INSERT INTO calendar_events(date, title) VALUES($a,$b)", "2027-01-02", "B"));
        Assert.Equal(a + 1, b);
    }

    [Theory]
    [InlineData("100%", "100!%")]
    [InlineData("a_b", "a!_b")]
    [InlineData("[x]!", "![x]!!")]
    public void LikeLiteral_maskiert_Musterzeichen(string input, string expected) =>
        Assert.Equal(expected, SqlDialect.LikeLiteral(input));

    [Fact]
    public async Task Audit_Suche_nimmt_Prozent_woertlich()
    {
        using var app = new AppFactory();
        var http = app.Admin();
        await http.PostAsJsonAsync("/api/releases", new { name = "Rabatt 100% sicher" });
        await http.PostAsJsonAsync("/api/releases", new { name = "Rabatt 1000 sicher" });

        var hits = await http.GetFromJsonAsync<JsonElement>("/api/audit?q=" + Uri.EscapeDataString("100%"));
        var details = hits.EnumerateArray().Select(e => e.GetProperty("detail").GetString()).ToList();
        Assert.Contains(details, d => d!.Contains("100%"));
        Assert.DoesNotContain(details, d => d!.Contains("1000"));
    }
}
