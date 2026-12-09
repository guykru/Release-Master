using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ReleaseMaster.Domain;
using Xunit;

namespace ReleaseMaster.Tests;

/// <summary>Folgepaket der Prüfung vom 9.12.2026. Eigene App, weil die Zahlen vom gespeicherten Stand abhängen.</summary>
public sealed class ReviewPackage3Tests(AppFactory app) : IClassFixture<AppFactory>
{
    private static ByteArrayContent Csv(string text) => new(Encoding.UTF8.GetBytes(text));

    [Fact]
    public async Task Heat_Vorschau_nennt_was_entfernt_wird_und_Datei_aendert_keinen_Stand_aus_dem_Abgleich()
    {
        var admin = app.Admin();
        var db = new Db(app.DbPath, pooling: false);
        HeatStore.Save(db, [new HeatChange("5001", "Requested", "Aus dem Abgleich")], "Heat", "System", "Abgleich");
        const string first = "ChangeNumber;Status;Subject\n5001;Approved;Aus dem Abgleich\n5002;Approved;B\n5003;Approved;C\n";
        (await admin.PostAsync("/api/heat/import?name=a.csv&commit=true", Csv(first))).EnsureSuccessStatusCode();

        var changes = (await admin.GetFromJsonAsync<JsonElement>("/api/heat/changes")).GetProperty("changes").EnumerateArray().ToList();
        var synced = changes.Single(x => x.GetProperty("number").GetString() == "5001");
        Assert.Equal("Requested", synced.GetProperty("status").GetString());
        Assert.Equal("Heat", synced.GetProperty("source").GetString());

        // Die Vorschau sagt vorher, dass zwei Changes verschwinden, und entfernt selbst nichts.
        const string second = "ChangeNumber;Status;Subject\n5004;Approved;D\n";
        var preview = await (await admin.PostAsync("/api/heat/import?name=b.csv", Csv(second))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, preview.GetProperty("removes").GetInt32());
        Assert.Equal(3, (await admin.GetFromJsonAsync<JsonElement>("/api/heat/changes")).GetProperty("changes").EnumerateArray().Count(x => x.GetProperty("number").GetString()!.StartsWith('5')));
        var done = await (await admin.PostAsync("/api/heat/import?name=b.csv&commit=true", Csv(second))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, done.GetProperty("removed").GetInt32());
        var left = (await admin.GetFromJsonAsync<JsonElement>("/api/heat/changes")).GetProperty("changes").EnumerateArray().Select(x => x.GetProperty("number").GetString()!).Where(n => n.StartsWith('5')).Order().ToArray();
        Assert.Equal(["5001", "5004"], left);
    }

    [Fact]
    public async Task Cockpit_laedt_nur_die_Changes_des_Releases()
    {
        var admin = app.Admin();
        // Über den Abgleich gespeichert: ein Export in einem anderen Test entfernt sie nicht.
        HeatStore.Save(new Db(app.DbPath, pooling: false), [new HeatChange("6001", "Approved", "Eins", new Dictionary<string, string> { ["Team"] = "A" }), new HeatChange("6002", "Approved", "Zwei")], "Heat", "System", "Abgleich");
        var rid = await Flow.Release(admin, "Nur meine Changes");
        (await admin.PostAsJsonAsync("/api/heat/changes/entries", new { releaseId = rid, numbers = new[] { "6001" } })).EnsureSuccessStatusCode();
        var d = await admin.GetFromJsonAsync<JsonElement>($"/api/heat/changes?release={rid}");
        var row = Assert.Single(d.GetProperty("changes").EnumerateArray());
        Assert.Equal("6001", row.GetProperty("number").GetString());
        Assert.Empty(row.GetProperty("extra").EnumerateObject());
        Assert.True(d.GetProperty("total").GetInt32() >= 2);
    }

    [Fact]
    public async Task Audit_Trail_laesst_sich_blaettern_und_durchsuchen()
    {
        var admin = app.Admin();
        var db = new Db(app.DbPath, pooling: false);
        db.Write(tx => { for (var i = 0; i < 450; i++) tx.Audit("blaetter-test", "Probe", "Zeile " + i); return 0; });
        var first = (await admin.GetFromJsonAsync<JsonElement>("/api/audit?q=blaetter-test")).EnumerateArray().ToList();
        Assert.Equal(200, first.Count);
        var before = first[^1].GetProperty("id").GetInt64();
        var second = (await admin.GetFromJsonAsync<JsonElement>($"/api/audit?q=blaetter-test&before={before}")).EnumerateArray().ToList();
        Assert.Equal(200, second.Count);
        Assert.All(second, x => Assert.True(x.GetProperty("id").GetInt64() < before));
        var third = (await admin.GetFromJsonAsync<JsonElement>($"/api/audit?q=blaetter-test&before={second[^1].GetProperty("id").GetInt64()}")).GetArrayLength();
        Assert.Equal(50, third);
        Assert.Single((await admin.GetFromJsonAsync<JsonElement>("/api/audit?q=Zeile 449")).EnumerateArray());
    }

    [Fact]
    public async Task Import_Assistent_ist_ohne_Einschalten_aus()
    {
        var r = await app.Admin().PostAsJsonAsync("/api/apps/import/assist/columns", new { header = new[] { "Name" }, rows = Array.Empty<string[]>(), table = "x", samples = false, dryRun = true });
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
    }

    [Fact]
    public async Task Lokaler_Assistent_nimmt_keine_Adresse_im_Internet()
    {
        var admin = app.Admin();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Assistant:Provider"] = "Lokal", ["Assistant:Url"] = "https://8.8.8.8/v1" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Assistant:Provider"] = "Lokal", ["Assistant:Url"] = "http://10.0.0.5:11434/v1" })).StatusCode);
    }

    [Fact]
    public void Sicherungsordner_im_Programm_oder_Systemordner_bekommt_kein_Recht()
    {
        var program = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (program.Length > 0) Assert.NotNull(ReleaseMaster.Setup.ServiceAccount.BackupFolderProblem(Path.Combine(program, "Release Master")));
        Assert.NotNull(ReleaseMaster.Setup.ServiceAccount.BackupFolderProblem(ReleaseMaster.Update.UpdateHelperPaths.DefaultRoot));
        Assert.NotNull(ReleaseMaster.Setup.ServiceAccount.BackupFolderProblem(Path.GetPathRoot(Path.GetTempPath())!));
        var ok = Directory.CreateTempSubdirectory("rm-sicherung");
        try { Assert.Null(ReleaseMaster.Setup.ServiceAccount.BackupFolderProblem(ok.FullName)); }
        finally { ok.Delete(); }
    }
}
