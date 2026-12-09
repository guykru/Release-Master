using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ReleaseMaster.Domain;
using static ReleaseMaster.Tests.Flow;

namespace ReleaseMaster.Tests;

public sealed class InventoryTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    // Anonymisiert: erfundener Server und Release-Name, keine Kundendaten.
    private const string Json = """
        {
          "metadata": { "Timestamp": "26-11-2026 14:38:53", "Computername": "SRV-TEST-0001", "Release": "R2026.12.02 - Admin" },
          "WindowsUpdates": [
            { "HotfixID": "KB5000001", "Description": "Update", "InstalledOn": "26-11-2026" },
            { "HotfixID": "KB5000002", "Description": "Security Update", "InstalledOn": "26-11-2026" } ],
          "Applications": [
            { "Name": "Google Chrome", "Version": "158.0.1" },
            { "Name": "Adobe Acrobat (64-bit)", "Version": "26.003.1" },
            { "Name": "Toad for Oracle 2026 R1 (64-bit)", "Version": "26.1.1" },
            { "Name": "PDF Architect 7 Edit Module", "Version": "7.1.14" },
            { "Name": "PDF Architect 7 View Module", "Version": "7.1.14" },
            { "Name": "Beispiel Neu", "Version": "1.0" },
            { "Name": "crystalreports.dataaccess.driver.p2soutlk-4.0-core-32", "Version": "14.0.3.613" },
            { "Name": "vs_clickoncebootstrappermsi", "Version": "17.14.1" },
            { "Name": "Microsoft .NET Host - 9.0.22 (x64)", "Version": "72.88.1" },
            { "Name": "Office 16 Click-to-Run Localization Component", "Version": "16.0.1" },
            { "Name": "Google Chrome", "Version": "158.0.1" }
          ]
        }
        trailing text from a pasted question
        """;

    [Fact]
    public void Parse_liest_das_erste_Objekt_und_ignoriert_Text_dahinter()
    {
        var inv = InventoryReader.Parse(Encoding.UTF8.GetBytes(Json));
        Assert.Equal("SRV-TEST-0001", inv.Computer);
        Assert.Equal("R2026.12.02 - Admin", inv.Release);
        Assert.Equal(11, inv.Apps.Count);
        Assert.Equal(["KB5000001", "KB5000002"], inv.Kbs.Select(k => k.Id));
    }

    [Fact]
    public void Parse_lehnt_Dateien_ohne_Applications_ab()
    {
        Assert.Throws<ImportException>(() => InventoryReader.Parse("{\"a\":1}"u8.ToArray()));
        Assert.Throws<ImportException>(() => InventoryReader.Parse("kein json"u8.ToArray()));
    }

    [Theory]
    [InlineData("crystalreports.dataaccess.driver.p2soutlk-4.0-core-32", true)]
    [InlineData("vs_clickoncebootstrappermsi", true)]
    [InlineData("Microsoft .NET Host - 9.0.22 (x64)", true)]
    [InlineData("Office 16 Click-to-Run Localization Component", true)]
    [InlineData("Google Chrome", false)]
    [InlineData("Toad for Oracle 2026 R1 (64-bit)", false)]
    [InlineData("WinSCP", false)]
    public void Teilkomponenten_werden_ausgeblendet(string name, bool noise) => Assert.Equal(noise, InventoryReader.NoiseKind(name) is not null);

    [Fact]
    public void Namen_werden_ohne_Architektur_Version_und_Jahrgang_verglichen()
    {
        Assert.Equal("adobe acrobat", InventoryReader.Normalize("Adobe Acrobat (64-bit)"));
        Assert.Equal("toad for oracle", InventoryReader.Normalize("Toad for Oracle 2026 R1 (64-bit)"));
        Assert.Equal("7 zip", InventoryReader.Normalize("7-Zip 26.05 (x64 edition)"));
    }

    private async Task<long> NewApp(HttpClient a, string name, string version = "1.0")
    {
        var r = await a.PostAsJsonAsync("/api/apps", new { name, customer = "Musterbank AG", version });
        return await Id(r);
    }

    private static async Task<JsonElement> Read(HttpClient a, string customer = "Musterbank AG")
    {
        var r = await a.PostAsync("/api/apps/inventory/read?name=inv.json&customer=" + Uri.EscapeDataString(customer), new ByteArrayContent(Encoding.UTF8.GetBytes(Json)));
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Einlesen_ordnet_zu_blendet_aus_und_zaehlt()
    {
        var a = _app.Admin();
        var chrome = await NewApp(a, "Google Chrome", "157.0.0");
        var acro = await NewApp(a, "Adobe Acrobat Pro DC", "25.1");
        await NewApp(a, "Toad for Oracle", "26.1.1");
        await NewApp(a, "PDF Architect", "6.0");
        var res = await Read(a);
        var rows = res.GetProperty("rows").EnumerateArray().ToList();
        string St(string name) => rows.Single(x => x.GetProperty("appName").ValueKind != JsonValueKind.Null && x.GetProperty("appName").GetString() == name).GetProperty("status").GetString()!;
        Assert.Equal("changed", St("Google Chrome"));
        Assert.Equal("changed", St("Adobe Acrobat Pro DC"));
        Assert.Equal("same", St("Toad for Oracle"));
        Assert.Equal("changed", St("PDF Architect"));
        Assert.Single(rows, x => x.GetProperty("status").GetString() == "new");
        Assert.Equal(4, res.GetProperty("hidden").GetInt32());
        Assert.Equal(2, res.GetProperty("duplicates").GetInt32());
        Assert.Equal(2, res.GetProperty("kbs").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, res.GetProperty("release").ValueKind);
        _ = chrome; _ = acro;
    }

    [Fact]
    public async Task Release_wird_ueber_den_Namen_erkannt_und_KBs_kommen_einmal_als_Eintrag()
    {
        var a = _app.Admin();
        var rid = await Id(await a.PostAsJsonAsync("/api/releases", new { name = "R2026.12.02 - Admin", customer = "Musterbank AG", planned = "2026-12-15" }));
        var chrome = await NewApp(a, "Google Chrome", "157.0.0");
        var res = await Read(a, "");
        Assert.Equal(rid, res.GetProperty("release").GetProperty("id").GetInt64());
        Assert.Equal("Musterbank AG", res.GetProperty("customer").GetString());
        var body = new
        {
            file = "inv.json", computer = "SRV-TEST-0001", customer = "Musterbank AG", releaseId = rid, month = "11.2026",
            updates = new[] { new { appId = chrome, version = "158.0.1", found = "Google Chrome" } },
            news = new[] { new { name = "Beispiel Neu", version = "1.0" } },
            kbs = new[] { new { id = "KB5000001", kind = "Update", installedOn = "26-11-2026" }, new { id = "KB5000002", kind = "Security Update", installedOn = "26-11-2026" } },
        };
        (await a.PostAsJsonAsync("/api/apps/inventory/commit", body)).EnsureSuccessStatusCode();
        (await a.PostAsJsonAsync("/api/apps/inventory/commit", body)).EnsureSuccessStatusCode();
        Assert.Equal("158.0.1", (await a.GetFromJsonAsync<JsonElement>($"/api/apps/{chrome}")).GetProperty("version").GetString());
        var list = await a.GetFromJsonAsync<JsonElement>("/api/apps");
        Assert.Equal(2, list.GetArrayLength());
        var entries = await a.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/entries");
        Assert.Single(entries.EnumerateArray());
        Assert.Contains("KB5000001", entries[0].GetProperty("description").GetString());
        var audit = await a.GetFromJsonAsync<JsonElement>("/api/audit");
        Assert.Contains(audit.EnumerateArray(), x => x.GetProperty("action").GetString() == "Inventar eingelesen"
            && x.GetProperty("detail").GetString()!.Contains("Google Chrome: 157.0.0 → 158.0.1"));
    }

    [Fact]
    public async Task Von_Hand_geaenderte_Zuordnung_wird_fuer_den_naechsten_Import_gemerkt()
    {
        var a = _app.Admin();
        var id = await NewApp(a, "Beispiel Altname", "0.9");
        (await a.PostAsJsonAsync("/api/apps/inventory/commit", new
        {
            file = "inv.json", computer = "SRV-TEST-0001", customer = "Musterbank AG",
            updates = new[] { new { appId = id, version = "1.0", found = "Beispiel Neu" } },
        })).EnsureSuccessStatusCode();
        var rows = (await Read(a)).GetProperty("rows").EnumerateArray().ToList();
        var row = rows.Single(x => x.GetProperty("found").GetString() == "Beispiel Neu");
        Assert.Equal(id, row.GetProperty("appId").GetInt64());
        Assert.Equal("gemerkte Zuordnung", row.GetProperty("how").GetString());
    }

    [Fact]
    public async Task Ohne_Anmeldung_und_mit_falscher_Datei_wird_abgelehnt()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _app.CreateClient().PostAsync("/api/apps/inventory/read?name=x.json", new ByteArrayContent("{}"u8.ToArray()))).StatusCode);
        var r = await _app.Admin().PostAsync("/api/apps/inventory/read?name=x.json", new ByteArrayContent("{\"a\":1}"u8.ToArray()));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }
}
