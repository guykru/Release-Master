using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ReleaseMaster.Api;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

public sealed class HeatUnitTests
{
    [Theory]
    [InlineData("Cloud", "firma.ivanticloud.com", null)]
    [InlineData("Cloud", "https://firma.ivanticloud.com", "ohne https://")]
    [InlineData("Cloud", "firma.ivanticloud.com/HEAT", "ohne Pfad")]
    [InlineData("Cloud", "heat.firma.ch", ".ivanticloud.com")]
    [InlineData("Server", "heat.firma.ch", null)]
    [InlineData("Server", "heat.firma.ch:8443", null)]
    [InlineData("Server", "heat.firma.ch:99999", "kein gültiger")]
    [InlineData("Server", "user@heat.firma.ch", "ohne Pfad")]
    public void Adresse_wird_geprueft(string variant, string host, string? problem)
    {
        var p = HeatSettings.HostProblem(variant, host);
        if (problem is null) Assert.Null(p); else Assert.Contains(problem, p);
    }

    [Fact]
    public void Ticketnummern_aus_dem_Feld()
    {
        Assert.Equal(new[] { "4711" }, HeatSettings.Numbers("CHG 4711"));
        Assert.Equal(["4711", "4712"], HeatSettings.Numbers("4711, 4712"));
        // Ohne Kürzel erst ab drei Stellen, mit «CHG» davor auch kurze Nummern (Jira, Freshservice).
        Assert.Empty(HeatSettings.Numbers("Version 12"));
        Assert.Equal(["1"], HeatSettings.Numbers("CHG-1"));
        Assert.Equal(["7"], HeatSettings.IncidentNumbers("INC 7"));
        Assert.Empty(HeatSettings.Numbers("INC 7, PRB 12"));
        // ServiceNow-Nummern und lange Znuny-Nummern.
        Assert.Equal(["30001"], HeatSettings.Numbers("CHG0030001"));
        Assert.Equal(["10001"], HeatSettings.IncidentNumbers("INC0010001"));
        Assert.Equal(["2026121210000012"], HeatSettings.Numbers("2026121210000012"));
        Assert.Equal(["123"], HeatSettings.Numbers("00123"));
    }

    private sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public HttpRequestMessage? Last;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Last = request;
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string body) => new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Test_erfolgreich_und_Schluessel_im_Header()
    {
        var fake = new Fake(_ => Json(HttpStatusCode.OK, """{"value":[{"ChangeNumber":4711,"Status":"Approved","Subject":"TLS"}]}"""));
        var r = await new HeatClient(new HttpClient(fake)).Test("firma.ivanticloud.com", "ABC123", default);
        Assert.True(r.Ok);
        Assert.All(r.Checks, c => Assert.Equal("ok", c.State));
        Assert.Equal("rest_api_key=ABC123", fake.Last!.Headers.GetValues("Authorization").Single());
        Assert.StartsWith("https://firma.ivanticloud.com/api/odata/businessobject/changes?", fake.Last.RequestUri!.ToString());
        Assert.Equal(HttpMethod.Get, fake.Last.Method);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "key")]
    [InlineData(HttpStatusCode.Forbidden, "perm")]
    [InlineData(HttpStatusCode.NotFound, "addr")]
    [InlineData(HttpStatusCode.InternalServerError, "addr")]
    public async Task Test_nennt_den_fehlerhaften_Schritt(HttpStatusCode code, string failed)
    {
        var r = await new HeatClient(new HttpClient(new Fake(_ => Json(code, "")))).Test("heat.firma.ch", "k", default);
        Assert.False(r.Ok);
        Assert.Equal(failed, r.Checks.First(c => c.State == "bad").Id);
    }

    [Fact]
    public async Task Test_ohne_Netz_meldet_Adresse()
    {
        var r = await new HeatClient(new HttpClient(new Fake(_ => throw new HttpRequestException("DNS")))).Test("heat.firma.ch", "k", default);
        Assert.Equal("addr", r.Checks.First(c => c.State == "bad").Id);
        Assert.Equal("skip", r.Checks.Single(c => c.Id == "key").State);
    }

    [Fact]
    public async Task Abgleich_fragt_nach_den_Nummern()
    {
        var fake = new Fake(_ => Json(HttpStatusCode.OK, """{"value":[{"ChangeNumber":4711,"Status":"Approved","Subject":"TLS"},{"ChangeNumber":"4712","Status":"Requested"}]}"""));
        var list = await new HeatClient(new HttpClient(fake)).Fetch("heat.firma.ch", "k", ["4711", "4712"], default);
        Assert.Equal(2, list.Count);
        Assert.Contains("ChangeNumber eq 4711 or ChangeNumber eq 4712", Uri.UnescapeDataString(fake.Last!.RequestUri!.Query));
    }

    private static Entry E(string reference) =>
        new(1, 1, "Freigegeben", "Neu", "Titel", "B", "F", "T", "System", reference, "S. Brunner", "P", "Getestet", "Gering", "Keine", 1, "", "", "M");

    private static HeatState S(DateTime at, params (string, string)[] rows) =>
        new(true, rows.ToDictionary(x => x.Item1, x => x.Item2), ["Approved", "Scheduled"], at, "Heat");

    private static Entry X(string reference, string why) => E(reference) with { CabException = why, CabExceptionBy = "admin", CabExceptionAt = "2026-12-09T15:00:00Z" };

    [Fact]
    public void Gate_zaehlt_Ausnahme_ohne_CAB_als_erledigt_und_nennt_sie()
    {
        var now = DateTime.UtcNow;
        var g = Gates.HeatGate([E("4711"), X("4712", "Notfall-Fix"), X("INC 9001", "Störung")], S(now, ("4711", "Approved"), ("4712", "Requested")), now);
        Assert.True(g.Ok, g.Detail);
        Assert.Contains("2 Ausnahmen ohne CAB", g.Detail);
        Assert.Contains("4712 (Notfall-Fix)", g.Detail);
        // Ohne Ausnahme bleibt der nicht genehmigte Change offen.
        Assert.False(Gates.HeatGate([E("4711"), E("4712")], S(now, ("4711", "Approved"), ("4712", "Requested")), now).Ok);
        // Nur Ausnahmen: erfüllt, auch wenn der Stand aus Heat alt ist.
        var only = Gates.HeatGate([X("4712", "Hotfix")], S(now.AddDays(-3), ("4712", "Requested")), now);
        Assert.True(only.Ok, only.Detail);
        // Eine Begründung nur aus Leerzeichen ist keine Ausnahme.
        Assert.False(Gates.HeatGate([X("4712", "  ")], S(now, ("4712", "Requested")), now).Ok);
    }

    [Fact]
    public void Versiegelte_Fassung_ohne_Ausnahme_bleibt_unveraendert()
    {
        Assert.DoesNotContain("cabException", Seal.Serialize(new SealedRelease(1, "R", "K", "v1.0", "", "a", [], "t", [Seal.From(E("4711"))])));
        Assert.Contains("Notfall-Fix (gesetzt von admin", Seal.Serialize(new SealedRelease(1, "R", "K", "v1.0", "", "a", [], "t", [Seal.From(X("4711", "Notfall-Fix"))])));
    }

    [Fact]
    public void Gate_inaktiv_ohne_Anbindung()
    {
        Assert.False(Gates.HeatGate([E("4711")], HeatState.Off, DateTime.UtcNow).Active);
    }

    [Fact]
    public void Gate_erfuellt_wenn_alle_genehmigt()
    {
        var now = DateTime.UtcNow;
        var g = Gates.HeatGate([E("CHG 4711"), E("4712")], S(now, ("4711", "Approved"), ("4712", "scheduled")), now);
        Assert.True(g.Active);
        Assert.True(g.Ok, g.Detail);
    }

    [Fact]
    public void Gate_offen_bei_nicht_genehmigt_unbekannt_oder_alt()
    {
        var now = DateTime.UtcNow;
        var g = Gates.HeatGate([E("4711"), E("4713"), E("ohne")], S(now, ("4711", "Requested")), now);
        Assert.False(g.Ok);
        Assert.Contains("nicht genehmigt: 4711 (Requested)", g.Detail);
        Assert.Contains("nicht im Ticket-System gefunden: 4713", g.Detail);
        Assert.Contains("ohne Ticketnummer", g.Detail);
        var old = Gates.HeatGate([E("4711")], S(now.AddHours(-25), ("4711", "Approved")), now);
        Assert.False(old.Ok);
        Assert.Contains("älter als 24 Stunden", old.Detail);
    }

    [Fact]
    public void Gate_offen_wenn_ein_genehmigter_Change_seit_ueber_24_Stunden_nicht_mehr_gelesen_wurde()
    {
        // Ein frischer Lauf (z. B. Import einer Datei ohne diesen Change) macht einen alten Stand nicht frisch.
        var now = DateTime.UtcNow;
        var state = S(now, ("4711", "Approved"), ("4712", "Approved")) with
        {
            FetchedAt = new Dictionary<string, DateTime> { ["4711"] = now.AddHours(-30), ["4712"] = now },
        };
        var g = Gates.HeatGate([E("4711"), E("4712")], state, now);
        Assert.False(g.Ok);
        Assert.Contains("Stand älter als 24 Stunden: 4711", g.Detail);
        Assert.True(Gates.HeatGate([E("4712")], state, now).Ok);
    }

    [Theory]
    [InlineData("127.0.0.1:8443", true)]
    [InlineData("169.254.169.254", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("10.20.30.40", false)]
    [InlineData("8.8.8.8:443", false)]
    public async Task Heat_Adresse_auf_diesem_Rechner_wird_abgelehnt(string host, bool refused)
    {
        Assert.Equal(refused, await NetGuard.HeatProblem(host, default) is not null);
        Assert.True(NetGuard.IsLocalMachine(System.Net.IPAddress.Parse("::ffff:127.0.0.1")));
        Assert.True(NetGuard.IsLocalMachine(System.Net.IPAddress.IPv6Loopback));
    }

    [Theory]
    [InlineData("http://127.0.0.1:11434/v1", true)]
    [InlineData("http://10.1.2.3/v1", true)]
    [InlineData("http://192.168.1.5:8000/v1", true)]
    [InlineData("https://8.8.8.8/v1", false)]
    [InlineData("https://172.32.0.1/v1", false)]
    public async Task Lokaler_Assistent_nur_im_eigenen_Netz(string url, bool ok)
    {
        Assert.Equal(ok, await NetGuard.LocalAssistantProblem(url, default) is null);
    }

    [Fact]
    public void Export_wird_gelesen()
    {
        var t = new SourceTable("Changes", ["ChangeNumber", "Subject", "Status"], [["4711", "TLS", "Approved"], ["", "leer", "x"], ["CHG 4712", "", "Requested"]], [2, 3, 4], []);
        var list = HeatImport.Read([t]);
        Assert.Equal(2, list.Count);
        Assert.Equal("Requested", list.Single(c => c.Number == "4712").Status);
        Assert.Throws<ImportException>(() => HeatImport.Read([new SourceTable("x", ["A", "B"], [["1", "2"]], [2], [])]));
    }

    [Fact]
    public void Export_mit_Titelzeile_und_allen_Spalten()
    {
        // Heat stellt beim Export manchmal eine Titelzeile voran; die Kopfzeile steht dann darunter.
        var t = new SourceTable("Changes", ["Change Export to Excel - All Columns", "Spalte 2", "Spalte 3", "Spalte 4", "Spalte 5"],
            [["Change Number", "Status", "Subject", "Owner", "Technology"], ["4711", "Approved", "TLS", "S. Brunner", "Citrix"], ["4712", "Requested", "", "", "Windows"]],
            [2, 3, 4], []);
        var list = HeatImport.Read([t]);
        Assert.Equal(2, list.Count);
        var c = list.Single(x => x.Number == "4711");
        Assert.Equal("TLS", c.Subject);
        Assert.Equal("S. Brunner", c.Extra!["Owner"]);
        Assert.Equal("Citrix", c.Extra["Technology"]);
        Assert.False(c.Extra.ContainsKey("Status"));
        Assert.False(list.Single(x => x.Number == "4712").Extra!.ContainsKey("Owner"));
    }

    [Fact]
    public void Spalte_wird_nach_Namen_gefunden()
    {
        var x = new Dictionary<string, string> { ["OwnerTeam"] = "Team A", ["Owner"] = "S. Brunner", ["Change Description"] = "Text" };
        Assert.Equal("S. Brunner", HeatChangesApi.Pick(x, ["owner"]));
        Assert.Equal("Text", HeatChangesApi.Pick(x, ["description"]));
        Assert.Equal("", HeatChangesApi.Pick(x, ["rollback"]));
    }

    [Fact]
    public void Incident_Nummern_zaehlen_nicht_als_Change()
    {
        Assert.Equal(new[] { "4711" }, HeatSettings.Numbers("CHG 4711, INC 12345"));
        Assert.Empty(HeatSettings.Numbers("INC-12345"));
        Assert.Equal(new[] { "12345" }, HeatSettings.IncidentNumbers("CHG 4711, inc 12345"));
    }

    [Fact]
    public void Incident_Export_wird_erkannt_und_laesst_sich_uebersteuern()
    {
        var t = new SourceTable("Incidents", ["IncidentNumber", "Status", "Subject", "Service"], [["12345", "Resolved", "Login langsam", "Citrix"]], [2], []);
        var (kind, list) = HeatImport.ReadAny([t]);
        Assert.Equal(HeatImport.Incidents, kind);
        Assert.Equal("Citrix", list.Single().Extra!["Service"]);
        Assert.Equal(HeatImport.Changes, HeatImport.ReadAny([t], HeatImport.Changes).Kind);
        var c = new SourceTable("Changes", ["ChangeNumber", "Status", "Incident Number"], [["4711", "Approved", "12345"]], [2], []);
        Assert.Equal(HeatImport.Changes, HeatImport.ReadAny([c]).Kind);
    }

    [Fact]
    public void Incident_Export_wird_am_Dateinamen_erkannt_auch_mit_Change_Spalte()
    {
        // Ivanti-Incident-Export: verknüpfter Change pro Zeile verschieden, Nummernspalte heisst nur «Number».
        var t = new SourceTable("Data", ["Number", "Summary", "Status", "Change"],
            [["90001", "Login langsam", "Resolved", "4711"], ["90002", "Drucker", "Active", "4712"]], [2, 3], []);
        var info = new HeatReadInfo();
        var (kind, list) = HeatImport.ReadAny([t], null, info, "Incident Export to Excel - All Columns2026_12_09.xlsx");
        Assert.Equal(HeatImport.Incidents, kind);
        Assert.Equal(new[] { "90001", "90002" }, list.Select(x => x.Number).OrderBy(n => n).ToArray());
        Assert.Equal("am Dateinamen erkannt", info.KindReason);
        Assert.Equal(HeatImport.Changes, HeatImport.ReadAny([t], null, null, "Change Export to Excel.xlsx").Kind);
    }

    [Fact]
    public void Problem_Nummern_zaehlen_weder_als_Change_noch_als_Incident()
    {
        Assert.Equal(new[] { "4711" }, HeatSettings.Numbers("CHG 4711, PRB 2031, Problem 2032"));
        Assert.Empty(HeatSettings.Numbers("PRB-2031"));
        Assert.Equal(new[] { "2031", "2032" }, HeatSettings.ProblemNumbers("CHG 4711, prb 2031, Problem #2032, INC 12345"));
        Assert.Equal(new[] { "12345" }, HeatSettings.IncidentNumbers("PRB 2031, INC 12345"));
        Assert.Equal("CHG 4711, INC 5001, PRB 2031", HeatNames.Label("4711, INC 5001, PRB 2031"));
    }

    [Fact]
    public void Problem_Export_wird_erkannt_am_Namen_an_der_Spalte_und_an_typischen_Spalten()
    {
        var t = new SourceTable("Problems", ["ProblemNumber", "Status", "Subject", "Root Cause"], [["2031", "Open", "Login bricht ab", "Treiber"]], [2], []);
        var (kind, list) = HeatImport.ReadAny([t]);
        Assert.Equal(HeatImport.Problems, kind);
        Assert.Equal("2031", list.Single().Number);
        Assert.Equal(HeatImport.Problems, HeatImport.ReadAny([t], HeatImport.Problems).Kind);
        var d = new SourceTable("Data", ["Number", "Summary", "Status"], [["2031", "Login bricht ab", "Open"], ["2032", "Drucker", "Open"]], [2], []);
        Assert.Equal(HeatImport.Problems, HeatImport.ReadAny([d], null, null, "Problem Export to Excel.xlsx").Kind);
        var h = new SourceTable("Data", ["Number", "Summary", "Status", "Root Cause", "Workaround"], [["2031", "Login bricht ab", "Open", "x", "y"]], [2], []);
        Assert.Equal(HeatImport.Problems, HeatImport.ReadAny([h], null, null, "export.xlsx").Kind);
    }

    [Fact]
    public void Incident_Export_wird_an_typischen_Spalten_erkannt()
    {
        var t = new SourceTable("Data", ["Number", "Summary", "Status", "Urgency", "Impact"],
            [["90001", "Login langsam", "Resolved", "High", "Low"]], [2], []);
        var info = new HeatReadInfo();
        Assert.Equal(HeatImport.Incidents, HeatImport.ReadAny([t], null, info, "export.xlsx").Kind);
        Assert.Equal("an typischen Spalten erkannt", info.KindReason);
    }

    [Fact]
    public void Nummernspalte_mit_den_meisten_Nummern_gewinnt()
    {
        // Wie ein Heat-Export «All Columns»: RecId vorne mit zufälligen Ziffern, Betreff heisst «Summary», Nummer in «Change».
        var t = new SourceTable("Changes", ["RecId", "Summary", "Status", "Change", "Owner"],
            [["A1B2C3D45200EF", "VDA tauschen", "Pending Approval", "4711", "A. B."],
             ["9F8E7D6C5B4A3F", "Firewall", "Approved", "4712", "C. D."],
             ["AB212CDEFGHIJK", "Patch", "Approved", "4713", "E. F."]], [2, 3, 4], []);
        var (kind, list) = HeatImport.ReadAny([t]);
        Assert.Equal(HeatImport.Changes, kind);
        Assert.Equal(new[] { "4711", "4712", "4713" }, list.Select(c => c.Number).OrderBy(n => n).ToArray());
        Assert.Equal("VDA tauschen", list.Single(c => c.Number == "4711").Subject);
    }

    [Fact]
    public void Vorschau_nennt_Spalten_und_uebersprungene_Zeilen()
    {
        // Heat-Export «All Columns» mit Titelzeile, RecId vorne, «Change ID» und «Summary».
        var t = new SourceTable("Changes", ["Change Export to Excel - All Columns", "Spalte 2", "Spalte 3", "Spalte 4", "Spalte 5"],
            [["RecId", "Change ID", "Summary", "Status", "Technology"],
             ["3F2504E04F8911D39A0C0305E82C3301", "5201", "VDA", "Pending Approval", "Workplace"],
             ["0A1B2C3D4E5F60718293A4B5C6D7E8F9", "5202", "Firewall", "Approved", "Network"],
             ["11223344556677889900AABBCCDDEEFF", "5203", "Patch", "", "Server"],
             ["FFEEDDCCBBAA00998877665544332211", "", "Leer", "Approved", "Server"],
             ["ABCDEFABCDEFABCDEFABCDEFABCDEF12", "5201", "VDA neu", "Approved", "Workplace"]],
            [2, 3, 4, 5, 6, 7], []);
        var info = new HeatReadInfo();
        var (kind, list) = HeatImport.ReadAny([t], null, info);
        Assert.Equal(HeatImport.Changes, kind);
        Assert.Equal(new[] { "5201", "5202" }, list.Select(c => c.Number).OrderBy(n => n).ToArray());
        Assert.Equal("Change ID", info.NumberColumn);
        Assert.Equal("Summary", info.SubjectColumn);
        Assert.Equal(2, info.HeaderRow);
        Assert.Equal(5, info.Rows);
        Assert.Equal(1, info.NoNumber);
        Assert.Equal(1, info.NoStatus);
        Assert.Equal(1, info.Duplicates);
        Assert.Equal("Approved", list.Single(c => c.Number == "5201").Status);
    }

    [Fact]
    public void Heat_All_Columns_wie_bei_Guy()
    {
        // Spaltenköpfe wie im echten Heat-Export «Change Export to Excel - All Columns». Früher griff «number» die Spalte
        // «PACC Number» (nur zwei Werte) statt «Change», und «Summary» galt nicht als Betreff.
        string[] head = ["Change", "Summary", "Status", "Priority", "Organizational Unit", "Customer", "Owner Team", "Owner", "Technology",
            "Created On", "Created By", "Change Type", "PACC Number", "Billable", "Change is Disruptive", "Risk Level", "Approval Status",
            "Approval", "Voted On", "Voted By", "Linked SR", "Service", "Justification"];
        string[] R(string nr, string summary, string status, string pacc, string votedBy) =>
            [nr, summary, status, "3", "IT", "Bank A", "Workplace", "A. Muster", "Workplace", "01.09.2026 10:00", "B. Muster", "Normal", pacc, "Ja",
             "Nein", "Low", "Approved", "Ja", "02.09.2026", votedBy, "", "Citrix", "Zeile 1\nZeile 2"];
        var rows = new List<string[]>
        {
            R("5200", "VDA tauschen", "Pending Approval", "5200", "C. Eins"),
            R("5200", "VDA tauschen", "Pending Approval", "5200", "D. Zwei"),
            R("5201", "Firewall", "Scheduled", "", ""),
            R("5202", "", "Ready for Implementation", "212", ""),
            R("5203", "Patch", "Approved", "", "E. Drei"),
        };
        var t = new SourceTable("Change Export", head, rows, [2, 3, 4, 5, 6], []);
        var info = new HeatReadInfo();
        var (kind, list) = HeatImport.ReadAny([t], null, info);
        Assert.Equal(HeatImport.Changes, kind);
        Assert.Equal("Change", info.NumberColumn);
        Assert.Equal("Status", info.StatusColumn);
        Assert.Equal("Summary", info.SubjectColumn);
        Assert.Equal(new[] { "5200", "5201", "5202", "5203" }, list.Select(c => c.Number).OrderBy(n => n).ToArray());
        var c = list.Single(x => x.Number == "5200");
        Assert.Equal("VDA tauschen", c.Subject);
        Assert.Equal("C. Eins\nD. Zwei", c.Extra!["Voted By"]);
        Assert.Equal(1, info.Duplicates);
    }

    [Theory]
    [InlineData("5200", true)]
    [InlineData("5200.0", true)]
    [InlineData("Change 5200", true)]
    [InlineData("CHG-0005200", true)]
    [InlineData("5200/1", true)]
    [InlineData("02.09.2026", false)]
    [InlineData("2026-09-02 10:00", false)]
    [InlineData("3F2504E04F8911D39A0C0305E82C3301", false)]
    [InlineData("12", false)]
    [InlineData("", false)]
    public void Ticketnummer_in_einer_Zelle(string value, bool ok) => Assert.Equal(ok, HeatImport.IsTicket(value));

    [Fact]
    public void Change_Spalte_mit_Text_vor_der_Nummer()
    {
        var t = new SourceTable("Changes", ["Change", "Summary", "Status", "PACC Number"],
            [["Change 5200", "A", "Approved", "5200"], ["Change 5201", "B", "Approved", ""], ["Change 5202", "C", "Approved", "212"]], [2, 3, 4], []);
        var info = new HeatReadInfo();
        var (_, list) = HeatImport.ReadAny([t], null, info);
        Assert.Equal("Change", info.NumberColumn);
        Assert.Equal(3, list.Count);
    }

    [Fact]
    public void Fehlermeldung_nennt_gelesene_Werte()
    {
        var t = new SourceTable("Changes", ["Change", "Status"], [["offen", "Approved"]], [2], []);
        var e = Assert.Throws<ImportException>(() => HeatImport.ReadAny([t]));
        Assert.Contains("«Change»: «offen»", e.Message);
    }

    [Fact]
    public void Nummernspalte_nach_Inhalt_wenn_Kopfzelle_falsch_gelesen()
    {
        // Wie bei Guy: Die Kopfzelle der Spalte «Change» kommt als «0» an, «PACC Number» hat nur zwei Werte.
        var rows = new List<string[]>();
        for (var i = 0; i < 20; i++)
            rows.Add([(6000 + i).ToString(), "Change " + i, i % 2 == 0 ? "Approved" : "Pending Approval", i == 3 ? "5200" : i == 7 ? "212" : "", "02.09.2026 10:00"]);
        rows.Add(["6000", "Change 0", "Approved", "", "03.09.2026 11:00"]); // zweite Abstimmung zum gleichen Change
        var t = new SourceTable("Data", ["0", "Summary", "Status", "PACC Number", "Created On"], rows, Enumerable.Range(2, rows.Count).ToArray(), []);
        var info = new HeatReadInfo();
        var (kind, list) = HeatImport.ReadAny([t], null, info);
        Assert.Equal(HeatImport.Changes, kind);
        Assert.Equal(20, list.Count);
        Assert.Contains("nach Inhalt erkannt", info.NumberColumn);
        Assert.Contains(list, c => c.Number == "6019" && c.Subject == "Change 19");
        Assert.False(list.Single(c => c.Number == "6003").Extra!.ContainsKey("0"));
    }
}

public sealed class HeatApiTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Schluessel_wird_geschuetzt_gespeichert_und_nie_ausgegeben()
    {
        var admin = app.Admin();
        var r = await admin.PutAsJsonAsync("/api/heat", new { variant = "Cloud", host = "firma.ivanticloud.com", apiKey = "GEHEIM-REF-123", intervalMinutes = 15 });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var text = await admin.GetStringAsync("/api/heat");
        Assert.DoesNotContain("GEHEIM-REF-123", text);
        var j = JsonDocument.Parse(text).RootElement;
        Assert.True(j.GetProperty("hasKey").GetBoolean());
        Assert.Equal("firma.ivanticloud.com", j.GetProperty("host").GetString());
        Assert.DoesNotContain("GEHEIM-REF-123", app.Strings("SELECT value FROM settings WHERE key='Heat:ApiKey'").Single());
        Assert.DoesNotContain("GEHEIM", app.Strings("SELECT detail FROM audit WHERE action='Anbindung Ticket-System eingerichtet'").Single());

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/heat", new { variant = "Cloud", host = "https://firma.ivanticloud.com" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/heat", new { variant = "Cloud", host = "heat.firma.ch" })).StatusCode);
        // Der gespeicherte Schlüssel geht nie an eine andere Adresse: weder beim Test noch beim Speichern.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/heat/test", new { variant = "Server", host = "angreifer.example:8443" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/heat", new { variant = "Server", host = "angreifer.example" })).StatusCode);
        Assert.Equal("firma.ivanticloud.com", (await admin.GetFromJsonAsync<JsonElement>("/api/heat")).GetProperty("host").GetString());
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/heat", new { variant = "Server", host = "heat.firma.ch", removeKey = true })).StatusCode);
        Assert.False((await admin.GetFromJsonAsync<JsonElement>("/api/heat")).GetProperty("hasKey").GetBoolean());

        var autor = app.As("heat-autor", "Autor");
        Assert.Equal(HttpStatusCode.Forbidden, (await autor.GetAsync("/api/heat")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await autor.PutAsJsonAsync("/api/heat", new { host = "x" })).StatusCode);
    }

    [Fact]
    public async Task Export_import_aktiviert_das_Gate()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Heat-Gate");
        var body = Flow.Complete("Heat-Test");
        var dict = JsonSerializer.Deserialize<Dictionary<string, object>>(JsonSerializer.Serialize(body))!;
        dict["reference"] = "CHG 47110";
        await Flow.Entry(admin, rid, dict);

        var csv = new ByteArrayContent(Encoding.UTF8.GetBytes("ChangeNumber;Status;Subject\n47110;Requested;TLS\n"));
        var r = await admin.PostAsync("/api/heat/import?name=changes.csv&commit=true", csv);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var gate = (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/cockpit")).GetProperty("gates").EnumerateArray().Single(g => g.GetProperty("id").GetString() == "heat");
        Assert.True(gate.GetProperty("active").GetBoolean());
        Assert.False(gate.GetProperty("ok").GetBoolean());

        csv = new ByteArrayContent(Encoding.UTF8.GetBytes("ChangeNumber;Status;Subject\n47110;Approved;TLS\n"));
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/heat/import?name=changes.csv&commit=true", csv)).StatusCode);
        gate = (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/cockpit")).GetProperty("gates").EnumerateArray().Single(g => g.GetProperty("id").GetString() == "heat");
        Assert.True(gate.GetProperty("ok").GetBoolean(), gate.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Changes_mit_allen_Spalten_ansehen_und_als_Eintrag_anlegen()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Heat-Liste");
        var csv = new ByteArrayContent(Encoding.UTF8.GetBytes(
            "ChangeNumber;Status;Subject;Owner;Description;Technology\n" +
            "58801;Approved;Citrix VDA 2411;S. Brunner;VDA auf allen Servern ersetzen;Citrix\n" +
            "58802;Requested;Firewall;;;Netz\n"));
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/heat/import?name=changes.csv&commit=true", csv)).StatusCode);

        // Lesen dürfen alle Angemeldeten, auch ohne Administrator-Rolle.
        var leser = app.As("heat-leser", "Leser");
        var j = await leser.GetFromJsonAsync<JsonElement>("/api/heat/changes");
        Assert.Contains("Technology", j.GetProperty("columns").EnumerateArray().Select(x => x.GetString()));
        var c = j.GetProperty("changes").EnumerateArray().Single(x => x.GetProperty("number").GetString() == "58801");
        Assert.True(c.GetProperty("approved").GetBoolean());
        Assert.Equal("Citrix", c.GetProperty("extra").GetProperty("Technology").GetString());
        Assert.Empty(c.GetProperty("uses").EnumerateArray());

        // Leser dürfen keinen Eintrag anlegen.
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.PostAsJsonAsync("/api/heat/changes/58801/entry", new { releaseId = rid })).StatusCode);

        var eid = await Flow.Id(await admin.PostAsJsonAsync("/api/heat/changes/58801/entry", new { releaseId = rid }));
        var e = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/entries");
        var entry = e.EnumerateArray().Single(x => x.GetProperty("id").GetInt64() == eid);
        Assert.Equal("Citrix VDA 2411", entry.GetProperty("title").GetString());
        Assert.Equal("58801", entry.GetProperty("reference").GetString());
        Assert.Equal("S. Brunner", entry.GetProperty("owner").GetString());
        Assert.Equal("VDA auf allen Servern ersetzen", entry.GetProperty("description").GetString());

        // Zweimal im gleichen Release geht nicht; unbekannter Change und fehlendes Release auch nicht.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/heat/changes/58801/entry", new { releaseId = rid })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync("/api/heat/changes/99999/entry", new { releaseId = rid })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/heat/changes/58801/entry", new { })).StatusCode);

        j = await leser.GetFromJsonAsync<JsonElement>("/api/heat/changes");
        c = j.GetProperty("changes").EnumerateArray().Single(x => x.GetProperty("number").GetString() == "58801");
        Assert.Equal(rid, c.GetProperty("uses").EnumerateArray().Single().GetProperty("releaseId").GetInt64());

        var audit = await admin.GetStringAsync("/api/audit");
        Assert.Contains("aus Change 58801", audit);
    }

    [Fact]
    public void Abgleich_ohne_Spalten_behaelt_die_Angaben_aus_dem_Export()
    {
        app.Admin();
        var db = app.OpenDb();
        HeatStore.Save(db, [new HeatChange("58901", "Requested", "A", new Dictionary<string, string> { ["Technology"] = "Citrix" })], "Export", "test", "1 Change");
        HeatStore.Save(db, [new HeatChange("58901", "Approved", "A")], "API", "system", "1 Change");
        var extra = db.Query("SELECT status, extra FROM heat_changes WHERE number='58901'", r => (r.GetString(0), r.GetString(1))).Single();
        Assert.Equal("Approved", extra.Item1);
        Assert.Contains("Citrix", extra.Item2);
    }

    [Fact]
    public async Task Mehrere_Changes_und_Incidents_an_ein_Release_haengen()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Heat-Mehrere");
        var changes = new ByteArrayContent(Encoding.UTF8.GetBytes("ChangeNumber;Status;Subject\n59101;Approved;Eins\n59102;Approved;Zwei\n"));
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/heat/import?name=c.csv&commit=true", changes)).StatusCode);

        var r = await admin.PostAsJsonAsync("/api/heat/changes/entries", new { releaseId = rid, numbers = new[] { "59101", "59102", "59199" } });
        var j = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, j.GetProperty("created").GetArrayLength());
        Assert.Equal("59199", j.GetProperty("skipped").EnumerateArray().Single().GetProperty("number").GetString());
        // Noch einmal: beide schon drin, nichts doppelt.
        j = await (await admin.PostAsJsonAsync("/api/heat/changes/entries", new { releaseId = rid, numbers = new[] { "59101", "59102" } })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, j.GetProperty("created").GetArrayLength());

        // Incidents: Vorschau erkennt die Art, speichert aber nichts; erst commit speichert.
        var inc = "IncidentNumber;Status;Subject;Service\n70001;Resolved;Login langsam;Citrix\n70002;Active;Drucker;Print\n";
        var p = await (await admin.PostAsync("/api/heat/import?name=i.csv", new ByteArrayContent(Encoding.UTF8.GetBytes(inc)))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Incidents", p.GetProperty("kind").GetString());
        Assert.True(p.GetProperty("preview").GetBoolean());
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>("/api/heat/incidents")).GetProperty("changes").EnumerateArray());
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/heat/import?name=i.csv&commit=true", new ByteArrayContent(Encoding.UTF8.GetBytes(inc)))).StatusCode);
        var incidents = await admin.GetFromJsonAsync<JsonElement>("/api/heat/incidents");
        Assert.Equal(2, incidents.GetProperty("changes").GetArrayLength());

        j = await (await admin.PostAsJsonAsync("/api/heat/incidents/entries", new { releaseId = rid, numbers = new[] { "70001", "70002" } })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, j.GetProperty("created").GetArrayLength());
        var entries = (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/entries")).EnumerateArray().ToList();
        var e = entries.Single(x => x.GetProperty("reference").GetString() == "INC 70001");
        Assert.Equal("Fehlerbehebung", e.GetProperty("category").GetString());
        Assert.Equal("Login langsam", e.GetProperty("title").GetString());
        // Incidents verändern den Stand der Changes nicht.
        Assert.DoesNotContain((await admin.GetFromJsonAsync<JsonElement>("/api/heat/changes")).GetProperty("changes").EnumerateArray(), x => x.GetProperty("number").GetString() == "70001");
        var used = (await admin.GetFromJsonAsync<JsonElement>("/api/heat/incidents")).GetProperty("changes").EnumerateArray().Single(x => x.GetProperty("number").GetString() == "70001");
        Assert.Equal(rid, used.GetProperty("uses").EnumerateArray().Single().GetProperty("releaseId").GetInt64());
    }

    [Fact]
    public async Task Neuer_Export_entfernt_fehlende_Changes_ohne_Eintrag()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Heat-Aufraeumen");
        var first = "ChangeNumber;Status;Subject\n60001;Approved;A\n60002;Approved;B\n60003;Approved;C\n";
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/heat/import?name=a.csv&commit=true", new ByteArrayContent(Encoding.UTF8.GetBytes(first)))).StatusCode);
        await Flow.Id(await admin.PostAsJsonAsync("/api/heat/changes/60003/entry", new { releaseId = rid }));
        var second = "ChangeNumber;Status;Subject\n60001;Approved;A\n";
        var r = await (await admin.PostAsync("/api/heat/import?name=b.csv&commit=true", new ByteArrayContent(Encoding.UTF8.GetBytes(second)))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(r.GetProperty("removed").GetInt32() >= 1);
        var nums = (await admin.GetFromJsonAsync<JsonElement>("/api/heat/changes")).GetProperty("changes").EnumerateArray().Select(x => x.GetProperty("number").GetString()).ToList();
        Assert.Contains("60001", nums);
        Assert.DoesNotContain("60002", nums);
        Assert.Contains("60003", nums); // steht in einem Eintrag, bleibt
    }

    [Fact]
    public async Task Importierte_Daten_loeschen()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Heat-Loeschen");
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/heat/import?name=c.csv&commit=true", new ByteArrayContent(Encoding.UTF8.GetBytes("ChangeNumber;Status;Subject\n61001;Approved;A\n")))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/heat/import?name=i.csv&commit=true", new ByteArrayContent(Encoding.UTF8.GetBytes("IncidentNumber;Status;Subject\n71001;Active;B\n")))).StatusCode);
        var eid = await Flow.Id(await admin.PostAsJsonAsync("/api/heat/changes/61001/entry", new { releaseId = rid }));

        Assert.Equal(HttpStatusCode.Forbidden, (await app.As("heat-autor2", "Autor").DeleteAsync("/api/heat/imported")).StatusCode);
        var r = await (await admin.DeleteAsync("/api/heat/imported")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(r.GetProperty("changes").GetInt32() >= 1);
        Assert.True(r.GetProperty("incidents").GetInt32() >= 1);
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>("/api/heat/incidents")).GetProperty("changes").EnumerateArray());
        // Der Eintrag im Release bleibt.
        var entry = (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/entries")).EnumerateArray().Single(x => x.GetProperty("id").GetInt64() == eid);
        Assert.Equal("61001", entry.GetProperty("reference").GetString());
    }

    [Fact]
    public async Task Ausnahme_ohne_CAB_beim_Anhaengen_und_Bearbeiten()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Heat-Ohne-CAB");
        var changes = new ByteArrayContent(Encoding.UTF8.GetBytes("ChangeNumber;Status;Subject\n59301;Requested;Notfall\n59302;Requested;Normal\n"));
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/heat/import?name=c.csv&commit=true", changes)).StatusCode);

        var tooLong = await admin.PostAsJsonAsync("/api/heat/changes/entries", new { releaseId = rid, numbers = new[] { "59301" }, cabException = new string('x', 1001) });
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        var j = await (await admin.PostAsJsonAsync("/api/heat/changes/entries", new { releaseId = rid, numbers = new[] { "59301" }, cabException = "Notfall-Fix, CAB am 12.12." }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, j.GetProperty("created").GetArrayLength());
        Assert.Equal(1, (await (await admin.PostAsJsonAsync("/api/heat/changes/entries", new { releaseId = rid, numbers = new[] { "59302" } }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("created").GetArrayLength());

        var entries = (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/entries")).EnumerateArray().ToList();
        var ex = entries.Single(x => x.GetProperty("reference").GetString() == "59301");
        Assert.Equal("Notfall-Fix, CAB am 12.12.", ex.GetProperty("cabException").GetString());
        Assert.NotEqual("", ex.GetProperty("cabExceptionBy").GetString());
        Assert.Equal("", entries.Single(x => x.GetProperty("reference").GetString() == "59302").GetProperty("cabException").GetString());
        var used = (await admin.GetFromJsonAsync<JsonElement>("/api/heat/changes?release=" + rid)).GetProperty("changes").EnumerateArray()
            .Single(x => x.GetProperty("number").GetString() == "59301");
        Assert.True(used.GetProperty("uses")[0].GetProperty("noCab").GetBoolean());

        // Speichern ohne das Feld lässt die Ausnahme stehen; leer hebt sie auf.
        var id = ex.GetProperty("id").GetInt64();
        var put = await admin.PutAsJsonAsync($"/api/entries/{id}", new { category = "Neu", title = "Notfall", reference = "59301", rev = ex.GetProperty("rev").GetInt64() });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var rev = (await put.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("rev").GetInt64();
        Assert.Equal("Notfall-Fix, CAB am 12.12.", (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/entries")).EnumerateArray()
            .Single(x => x.GetProperty("id").GetInt64() == id).GetProperty("cabException").GetString());
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/entries/{id}", new { category = "Neu", title = "Notfall", reference = "59301", rev, cabException = "" })).StatusCode);
        Assert.Equal("", (await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{rid}/entries")).EnumerateArray()
            .Single(x => x.GetProperty("id").GetInt64() == id).GetProperty("cabException").GetString());

        var audit = (await admin.GetFromJsonAsync<JsonElement>("/api/audit")).EnumerateArray().ToList();
        Assert.Contains(audit, x => x.GetProperty("action").GetString() == "Ausnahme ohne CAB-Freigabe gesetzt" && x.GetProperty("detail").GetString()!.Contains("Notfall-Fix"));
        Assert.Contains(audit, x => x.GetProperty("action").GetString() == "Ausnahme ohne CAB-Freigabe aufgehoben" && x.GetProperty("detail").GetString()!.Contains($"#{id}"));
    }
}
