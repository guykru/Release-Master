using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

public sealed class AppImportTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "rm-apps-" + Guid.NewGuid().ToString("N") + ".db");
    private readonly Db _db;

    public AppImportTests()
    {
        _db = new Db(_path, pooling: false);
        _db.Init();
    }

    public void Dispose() => File.Delete(_path);

    private static readonly string[] Header = ["Applikation", "Version", "App-Owner", "Mandant", "Kritikalität", "Betriebszeit", "Bemerkung intern"];

    private static ImportRequest Req(params string[][] rows) => new(
        "Applikationsliste_2026.xlsx", "Blatt «Apps»", Header, rows.ToList(), Enumerable.Range(2, rows.Length).ToArray(),
        ["Name", "Version", "Verantwortlich", "Kunde", "Kritikalität", "Weitere Angaben", "Nicht übernehmen"],
        "Musterbank AG", null, false, "ABC123", false);

    [Fact]
    public void Vorschlag_ordnet_Spalten_ueber_ihren_Kopf_zu()
    {
        var s = AppImport.Suggest(Header);
        Assert.Equal(("Name", true), s[0]);
        Assert.Equal(("Version", true), s[1]);
        Assert.Equal(("Verantwortlich", true), s[2]);
        Assert.Equal(("Verantwortlich", false), AppImport.Suggest(["Technischer Owner"])[0]);
        Assert.Equal(("Kunde", true), s[3]);
        Assert.Equal(("Kritikalität", true), s[4]);
        Assert.Equal(("Betriebszeit", true), s[5]);
        Assert.Equal(("Weitere Angaben", false), s[6]);
    }

    [Fact]
    public void Vorschlag_vergibt_jedes_Feld_nur_einmal()
    {
        var s = AppImport.Suggest(["Name", "Bezeichnung"]);
        Assert.Equal("Name", s[0].Field);
        Assert.Equal("Weitere Angaben", s[1].Field);
    }

    [Theory]
    [InlineData("Stufe 1", "sehr hoch")]
    [InlineData("1", "sehr hoch")]
    [InlineData("B", "hoch")]
    [InlineData("Medium", "mittel")]
    [InlineData("niedrig", "tief")]
    [InlineData("", "")]
    [InlineData("vielleicht", null)]
    public void Kritikalitaet_wird_uebersetzt(string raw, string? expected) => Assert.Equal(expected, AppImport.Criticality(raw));

    [Fact]
    public void Vorschau_zeigt_neu_geaendert_unveraendert_und_Fehler()
    {
        AppImport.Commit(_db, Req(["Kernbanken", "2026.09", "R. Meier", "Musterbank AG", "Stufe 1", "24/7", "x"],
            ["SIC", "5.4", "A. Huber", "Musterbank AG", "1", "", ""]), "rmeier");

        var p = AppImport.Preview(_db, Req(
            ["Kernbanken", "2026.12", "R. Meier", "Musterbank AG", "Stufe 1", "24/7", "x"],
            ["sic", "5.4", "A. Huber", "MUSTERBANK AG", "1", "", ""],
            ["Karten", "1.0", "", "", "2", "", ""],
            ["", "1.0", "", "", "", "", ""],
            ["Karten", "1.1", "", "", "", "", ""],
            ["Fax", "", "", "", "vielleicht", "", ""]));

        Assert.Equal(["Geändert", "Unverändert", "Neu", "Fehler", "Fehler", "Fehler"], p.Rows.Select(r => r.Status));
        Assert.Equal(["Version: 2026.09 → 2026.12"], p.Rows[0].Changes);
        Assert.Equal("Musterbank AG", p.Rows[2].Customer);
        Assert.Contains("Name fehlt", p.Rows[3].Message);
        Assert.Contains("doppelt", p.Rows[4].Message);
        Assert.Contains("vielleicht", p.Rows[5].Message);
        Assert.Equal((1, 1, 1, 3), (p.New, p.Changed, p.Unchanged, p.Errors));
        Assert.Contains(p.CriticalityValues, v => v.Raw == "vielleicht" && v.Suggested == "");
    }

    [Fact]
    public void Leere_Zelle_ueberschreibt_vorhandenen_Wert_nicht()
    {
        AppImport.Commit(_db, Req(["CRM", "2.0", "S. Keller", "", "", "", ""]), "rmeier");
        var p = AppImport.Preview(_db, Req(["CRM", "", "", "", "", "", ""]));
        Assert.Equal("Unverändert", p.Rows[0].Status);
    }

    [Fact]
    public void Eigene_Uebersetzung_schlaegt_den_Vorschlag()
    {
        var r = Req(["Fax", "", "", "", "vielleicht", "", ""]) with { Values = new() { ["vielleicht"] = "tief" } };
        Assert.Equal("Neu", AppImport.Preview(_db, r).Rows[0].Status);
    }

    [Fact]
    public void Speichern_legt_an_aktualisiert_und_schreibt_einen_Audit_Eintrag()
    {
        AppImport.Commit(_db, Req(["Kernbanken", "2026.09", "R. Meier", "", "1", "24/7", "intern"]), "rmeier");
        var result = AppImport.Commit(_db, Req(["Kernbanken", "2026.12", "", "", "", "Mo-Fr", ""], ["Portal", "8.2", "S. Keller", "", "C", "", ""]), "rmeier");

        Assert.Equal((1, 1), (result.New, result.Changed));
        var apps = Apps.All(_db);
        var kb = apps.Single(a => a.Name == "Kernbanken");
        Assert.Equal(("2026.12", "R. Meier", "sehr hoch", "Musterbank AG"), (kb.F["version"], kb.F["owner"], kb.F["criticality"], kb.F["customer"]));
        Assert.Equal("Mo-Fr", kb.Extra["Betriebszeit"]);
        Assert.False(kb.Extra.ContainsKey("Bemerkung intern"));
        Assert.Contains("Zeile 2", kb.Origin);
        Assert.Equal("mittel", apps.Single(a => a.Name == "Portal").F["criticality"]);
        var audit = _db.Query("SELECT action, detail FROM audit ORDER BY id DESC LIMIT 1", r => (r.GetString(0), r.GetString(1))).Single();
        Assert.Equal("Applikationen importiert", audit.Item1);
        Assert.Contains("1 neu, 1 geändert", audit.Item2);
        Assert.Contains("ABC123", audit.Item2);
    }

    [Fact]
    public void Fehlende_werden_nur_beim_selben_Kunden_ausser_Betrieb_gesetzt()
    {
        AppImport.Commit(_db, Req(["Alt", "", "", "", "", "", ""], ["Bleibt", "", "", "", "", "", ""], ["Spital-App", "", "", "Kantonsspital", "", "", ""]), "rmeier");
        var r = Req(["Bleibt", "", "", "", "", "", ""]) with { RetireMissing = true };
        Assert.Equal(["Alt"], AppImport.Preview(_db, r).Missing);
        var result = AppImport.Commit(_db, r, "rmeier");
        Assert.Equal(1, result.Retired);
        var apps = Apps.All(_db).ToDictionary(a => a.Name);
        Assert.Equal("Ausser Betrieb", apps["Alt"].F["status"]);
        Assert.Equal("Aktiv", apps["Spital-App"].F["status"]);
    }

    [Fact]
    public void Zeile_mit_Fehler_setzt_die_Applikation_nicht_ausser_Betrieb()
    {
        AppImport.Commit(_db, Req(["Alt", "", "", "", "", "", ""], ["Beta", "", "", "", "", "", ""], ["Gamma", "", "", "", "", "", ""]), "rmeier");
        var r = Req(["Gamma", "", "", "", "", "", ""], ["Beta", "", "", "", "ultra", "", ""]) with { RetireMissing = true };
        Assert.Equal(["Alt"], AppImport.Preview(_db, r).Missing);
        AppImport.Commit(_db, r, "rmeier");
        Assert.Equal("Aktiv", Apps.All(_db).Single(a => a.Name == "Beta").F["status"]);
    }

    [Fact]
    public void Ohne_Namensspalte_wird_abgelehnt()
    {
        var r = Req(["x", "", "", "", "", "", ""]) with { Mapping = ["Weitere Angaben", "Version", "Verantwortlich", "Kunde", "Kritikalität", "Weitere Angaben", "Nicht übernehmen"] };
        Assert.Throws<ImportException>(() => AppImport.Preview(_db, r));
    }

    [Fact]
    public void Vorlage_wird_beim_Speichern_gemerkt_und_wiedergefunden()
    {
        AppImport.Commit(_db, Req(["CRM", "", "", "", "", "", ""]) with { SaveTemplate = true, Mapping = ["Name", "Version", "Verantwortlich", "Kunde", "Kritikalität", "Nicht übernehmen", "Nicht übernehmen"] }, "rmeier");
        var t = AppImport.Template(_db, Header);
        Assert.NotNull(t);
        Assert.Equal("Nicht übernehmen", t![5]);
        Assert.Null(AppImport.Template(_db, ["Etwas", "Anderes"]));
    }
}
