using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ReleaseMaster.Api;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Ticket-Systeme neben Ivanti (Heat): Profile für den Export-Import und die direkten Anbindungen an ServiceNow und Jira.</summary>
public sealed class ItsmUnitTests
{
    private static SourceTable T(string name, string[] header, params string[][] rows) =>
        new(name, header, rows.ToList(), Enumerable.Range(2, rows.Length).ToArray(), []);

    [Theory]
    [InlineData(ItsmTools.ServiceNow, "CHG0030001", "30001", "Changes")]
    [InlineData(ItsmTools.ServiceNow, "INC0010001", "10001", "Incidents")]
    [InlineData(ItsmTools.ServiceNow, "PRB0040002", "40002", "Problems")]
    [InlineData(ItsmTools.Bmc, "CRQ000000012345", "12345", "Changes")]
    [InlineData(ItsmTools.Bmc, "PBI000000001234", "1234", "Problems")]
    [InlineData(ItsmTools.Topdesk, "C2312-045", "2312045", "Changes")]
    [InlineData(ItsmTools.Topdesk, "I 2312 123", "2312123", "Incidents")]
    [InlineData(ItsmTools.Freshservice, "#CHN-12", "12", "Changes")]
    [InlineData(ItsmTools.Freshservice, "INC-7", "7", "Incidents")]
    [InlineData(ItsmTools.Jira, "ITSM-12", "12", null)]
    [InlineData(ItsmTools.Znuny, "2026121210000012", "2026121210000012", null)]
    public void Nummern_je_Tool(string tool, string cell, string number, string? kind)
    {
        var t = ItsmTools.Get(tool);
        Assert.Equal(number, t.Normalize(cell));
        Assert.Equal(kind, t.KindOf(cell));
    }

    [Fact]
    public void Unbekanntes_Tool_ist_Ivanti() => Assert.Equal(ItsmTools.Ivanti, ItsmTools.Get("gibtsnicht").Id);

    [Fact]
    public void ServiceNow_Export_Art_an_der_Nummer()
    {
        var sn = ItsmTools.Get(ItsmTools.ServiceNow);
        var info = new HeatReadInfo();
        var (kind, list) = HeatImport.ReadAny([T("Page 1", ["Number", "Short description", "State", "Assigned to"],
            ["INC0010001", "Login langsam", "In Progress", "A. Muster"], ["INC0010002", "Drucker", "New", ""], ["INC0010003", "VPN", "Resolved", ""])],
            null, info, "export.xlsx", sn);
        Assert.Equal(HeatImport.Incidents, kind);
        Assert.Equal(["10001", "10002", "10003"], list.Select(c => c.Number).Order());
        Assert.Equal("Login langsam", list.Single(c => c.Number == "10001").Subject);
        // Die Originalnummer bleibt als Spalte sichtbar.
        Assert.Equal("INC0010001", list.Single(c => c.Number == "10001").Extra!["Number"]);
        Assert.Contains("Form der Nummern", info.KindReason);
        Assert.Equal("ServiceNow", info.Tool);

        var (ck, changes) = HeatImport.ReadAny([T("change_request", ["Number", "State", "Short description"], ["CHG0030001", "Scheduled", "TLS"])], null, null, null, sn);
        Assert.Equal(HeatImport.Changes, ck);
        Assert.Equal("30001", Assert.Single(changes).Number);
    }

    [Fact]
    public void Jira_Export_mit_gemischten_Vorgangstypen()
    {
        var jira = ItsmTools.Get(ItsmTools.Jira);
        var table = T("Jira", ["Summary", "Issue key", "Issue id", "Issue Type", "Status"],
            ["Zertifikat erneuern", "ITSM-12", "10012", "Change", "Awaiting implementation"],
            ["Patch Datenbank", "ITSM-15", "10015", "[System] Change", "Planning"],
            ["Login langsam", "ITSM-13", "10013", "Incident", "Open"]);
        var info = new HeatReadInfo();
        var (kind, list) = HeatImport.ReadAny([table], null, info, "Jira.csv", jira);
        Assert.Equal(HeatImport.Changes, kind);
        Assert.Equal(["12", "15"], list.Select(c => c.Number).Order());
        Assert.Equal(1, info.OtherKind);
        Assert.Equal("Issue key", info.NumberColumn);

        var (ik, incidents) = HeatImport.ReadAny([table], HeatImport.Incidents, null, null, jira);
        Assert.Equal(HeatImport.Incidents, ik);
        Assert.Equal("13", Assert.Single(incidents).Number);
    }

    [Fact]
    public void Anderes_Tool_mit_eigener_Zuordnung()
    {
        var other = ItsmTools.Get(ItsmTools.Other);
        var cols = new ItsmColumns("Ticket-Nr.", "Zustand", "Titel", "Typ");
        var (kind, list) = HeatImport.ReadAny([T("x", ["Titel", "Ticket-Nr.", "Zustand", "Typ"], ["Server tauschen", "T-7", "Freigegeben", "Change"], ["Absturz", "T-8", "Offen", "Störung"])],
            null, null, "export.csv", other, cols);
        Assert.Equal(HeatImport.Changes, kind);
        var c = Assert.Single(list);
        Assert.Equal(("7", "Freigegeben", "Server tauschen"), (c.Number, c.Status, c.Subject));
        // Ohne Zuordnung: klare Meldung statt Raten.
        var e = Assert.Throws<ImportException>(() => HeatImport.ReadAny([T("x", ["A"], ["1"])], null, null, null, other, ItsmColumns.Empty));
        Assert.Contains("Spalten zuordnen", e.Message);
        Assert.Contains("Zustand", Assert.Throws<ImportException>(() => HeatImport.ReadAny([T("x", ["A", "B"], ["1", "2"])], null, null, null, other, cols)).Message);
    }

    [Fact]
    public void Ivanti_bleibt_wie_bisher()
    {
        var (kind, list) = HeatImport.ReadAny([T("Changes", ["Change", "Summary", "Status"], ["4711", "TLS", "Approved"])]);
        Assert.Equal(HeatImport.Changes, kind);
        Assert.Equal("4711", Assert.Single(list).Number);
        Assert.False(list[0].Extra!.ContainsKey("Change"));
    }

    [Theory]
    [InlineData(ItsmTools.Jira, "Cloud", "firma.atlassian.net", null)]
    [InlineData(ItsmTools.Jira, "Cloud", "jira.firma.ch", ".atlassian.net")]
    [InlineData(ItsmTools.Jira, "Server", "jira.firma.ch", null)]
    [InlineData(ItsmTools.ServiceNow, "Cloud", "firma.service-now.com", null)]
    [InlineData(ItsmTools.ServiceNow, "Cloud", "itsm.firma.ch", null)]
    [InlineData(ItsmTools.ServiceNow, "Cloud", "https://firma.service-now.com", "ohne https")]
    public void Adresse_je_Tool(string tool, string variant, string host, string? problem)
    {
        var p = HeatSettings.HostProblem(tool, variant, host);
        if (problem is null) Assert.Null(p); else Assert.Contains(problem, p);
    }

    [Fact]
    public void Projektschluessel()
    {
        Assert.True(HeatSettings.ValidProject("ITSM"));
        Assert.True(HeatSettings.ValidProject("CHG_2"));
        Assert.False(HeatSettings.ValidProject("itsm"));
        Assert.False(HeatSettings.ValidProject("IT SM\" OR 1=1"));
    }

    private sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Seen { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string body) => new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HeatSettings Sn(string auth = HeatSettings.AuthApiKey) =>
        new("Cloud", "firma.service-now.com", "k", false, 15, ["Scheduled"]) { Tool = ItsmTools.ServiceNow, ApiTool = ItsmTools.ServiceNow, Auth = auth, User = "svc-rm" };

    private static HeatSettings Jira(string variant = "Cloud") =>
        new(variant, variant == "Cloud" ? "firma.atlassian.net" : "jira.firma.ch", "t", false, 15, ["Completed"]) { Tool = ItsmTools.Jira, ApiTool = ItsmTools.Jira, User = "svc@firma.ch", Project = "ITSM" };

    [Fact]
    public async Task ServiceNow_Test_mit_API_Schluessel_und_Basic()
    {
        var fake = new Fake(_ => Json(HttpStatusCode.OK, """{"result":[{"number":"CHG0030001","state":"Scheduled","short_description":"TLS"}]}"""));
        var r = await new ServiceNowClient(new HttpClient(fake)).Test(Sn(), "GEHEIM", default);
        Assert.True(r.Ok);
        var req = Assert.Single(fake.Seen);
        Assert.StartsWith("https://firma.service-now.com/api/now/table/change_request?", req.RequestUri!.ToString());
        Assert.Equal("GEHEIM", req.Headers.GetValues("x-sn-apikey").Single());
        Assert.Null(req.Headers.Authorization);

        await new ServiceNowClient(new HttpClient(fake)).Test(Sn(HeatSettings.AuthBasic), "pw", default);
        var basic = fake.Seen[1];
        Assert.Equal("Basic", basic.Headers.Authorization!.Scheme);
        Assert.Equal("svc-rm:pw", Encoding.UTF8.GetString(Convert.FromBase64String(basic.Headers.Authorization.Parameter!)));
        Assert.False(basic.Headers.Contains("x-sn-apikey"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "key")]
    [InlineData(HttpStatusCode.Forbidden, "perm")]
    [InlineData(HttpStatusCode.NotFound, "addr")]
    public async Task ServiceNow_Fehler_werden_erklaert(HttpStatusCode code, string failed)
    {
        var r = await new ServiceNowClient(new HttpClient(new Fake(_ => Json(code, "")))).Test(Sn(), "k", default);
        Assert.False(r.Ok);
        Assert.Equal(failed, r.Checks.First(c => c.State == "bad").Id);
    }

    [Fact]
    public async Task ServiceNow_Abgleich_fragt_die_CHG_Nummern()
    {
        var fake = new Fake(_ => Json(HttpStatusCode.OK, """{"result":[{"number":"CHG0030001","state":"Scheduled","short_description":"TLS"},{"number":"CHG0030002","state":"Assess","short_description":"DB"}]}"""));
        var list = await new ServiceNowClient(new HttpClient(fake)).Fetch(Sn(), "k", ["30001", "30002", "nicht-zahl"], default);
        Assert.Equal(["30001", "30002"], list.Select(c => c.Number));
        Assert.Equal("Scheduled", list[0].Status);
        var q = Uri.UnescapeDataString(fake.Seen.Single().RequestUri!.Query);
        Assert.Contains("numberINCHG0030001,CHG00030001,", q);
        Assert.Contains(",CHG0030002,", q);
    }

    [Fact]
    public async Task Jira_Cloud_und_Data_Center()
    {
        var body = """{"issues":[{"key":"ITSM-12","fields":{"summary":"Zertifikat","status":{"name":"Completed"}}},{"key":"OTHER-12","fields":{"summary":"fremd","status":{"name":"x"}}}]}""";
        var fake = new Fake(_ => Json(HttpStatusCode.OK, body));
        var r = await new JiraClient(new HttpClient(fake)).Test(Jira(), "TOKEN", default);
        Assert.True(r.Ok);
        var cloud = fake.Seen[0];
        Assert.Equal("/rest/api/3/search/jql", cloud.RequestUri!.AbsolutePath);
        Assert.Equal("svc@firma.ch:TOKEN", Encoding.UTF8.GetString(Convert.FromBase64String(cloud.Headers.Authorization!.Parameter!)));
        Assert.Contains("project = \"ITSM\"", Uri.UnescapeDataString(cloud.RequestUri.Query));

        await new JiraClient(new HttpClient(fake)).Test(Jira("Server"), "PAT", default);
        var dc = fake.Seen[1];
        Assert.Equal("/rest/api/2/search", dc.RequestUri!.AbsolutePath);
        Assert.Equal(("Bearer", "PAT"), (dc.Headers.Authorization!.Scheme, dc.Headers.Authorization.Parameter));

        var list = JiraClient.Parse(body, "ITSM");
        var c = Assert.Single(list);
        Assert.Equal(("12", "Completed", "Zertifikat"), (c.Number, c.Status, c.Subject));
    }

    [Fact]
    public async Task Jira_unbekannter_Schluessel_bricht_den_Abgleich_nicht_ab()
    {
        // Jira lehnt eine Suche mit einem unbekannten Schlüssel ganz ab (400). Dann wird einzeln gefragt.
        var fake = new Fake(req =>
        {
            var q = Uri.UnescapeDataString(req.RequestUri!.Query);
            if (q.Contains("ITSM-99")) return Json(HttpStatusCode.BadRequest, """{"errorMessages":["Vorgang existiert nicht"]}""");
            return Json(HttpStatusCode.OK, """{"issues":[{"key":"ITSM-12","fields":{"summary":"A","status":{"name":"Completed"}}}]}""");
        });
        var list = await new JiraClient(new HttpClient(fake)).Fetch(Jira(), "t", ["12", "99"], default);
        Assert.Equal("12", Assert.Single(list).Number);
        Assert.Equal(3, fake.Seen.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "key")]
    [InlineData(HttpStatusCode.BadRequest, "perm")]
    [InlineData(HttpStatusCode.NotFound, "addr")]
    public async Task Jira_Fehler_werden_erklaert(HttpStatusCode code, string failed)
    {
        var r = await new JiraClient(new HttpClient(new Fake(_ => Json(code, "")))).Test(Jira(), "t", default);
        Assert.False(r.Ok);
        Assert.Equal(failed, r.Checks.First(c => c.State == "bad").Id);
    }
}

public sealed class ItsmApiTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Tool_waehlen_importieren_und_Schluessel_bleibt_beim_Tool()
    {
        var admin = app.Admin();
        // Vorher: Ivanti-Schlüssel gespeichert.
        (await admin.PutAsJsonAsync("/api/heat", new { variant = "Cloud", host = "firma.ivanticloud.com", apiKey = "IVANTI-KEY", intervalMinutes = 15 })).EnsureSuccessStatusCode();
        var before = await admin.GetFromJsonAsync<JsonElement>("/api/heat");
        Assert.Equal("ivanti", before.GetProperty("tool").GetString());
        Assert.True(before.GetProperty("configured").GetBoolean());
        Assert.Equal(9, before.GetProperty("tools").GetArrayLength());

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/heat/tool", new { tool = "gibtsnicht" })).StatusCode);
        (await admin.PutAsJsonAsync("/api/heat/tool", new { tool = "servicenow", displayName = "SNOW Bank" })).EnsureSuccessStatusCode();
        var st = await admin.GetFromJsonAsync<JsonElement>("/api/heat");
        Assert.Equal("servicenow", st.GetProperty("tool").GetString());
        Assert.Equal("SNOW Bank", st.GetProperty("displayName").GetString());
        // Die Vorgaben des alten Tools galten, also gelten jetzt die von ServiceNow.
        Assert.Equal("Scheduled, Implement, Review, Closed", st.GetProperty("approvedStatuses").GetString());
        // Der Ivanti-Schlüssel ruht und geht nie an ServiceNow.
        Assert.False(st.GetProperty("configured").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/heat/test", new { host = "firma.ivanticloud.com" })).StatusCode);
        var again = await admin.PutAsJsonAsync("/api/heat", new { variant = "Cloud", host = "firma.ivanticloud.com" });
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Contains("Tool ist neu", await again.Content.ReadAsStringAsync());

        // Export aus ServiceNow: Art an der Nummer, Tool am Ticket gespeichert, Audit nennt das Tool.
        var csv = new ByteArrayContent(Encoding.UTF8.GetBytes("Number;State;Short description\nCHG0030001;Scheduled;TLS\nCHG0030002;Assess;DB\n"));
        var r = await admin.PostAsync("/api/heat/import?name=export.csv&commit=true", csv);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("Changes", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("kind").GetString());
        Assert.Equal(["servicenow", "servicenow"], app.Strings("SELECT tool FROM heat_changes WHERE number IN ('30001','30002')"));
        Assert.Contains("aus ServiceNow", app.Strings("SELECT detail FROM audit WHERE action='Ticket-Export importiert'").Last());
        Assert.Contains("vorher Ivanti", app.Strings("SELECT detail FROM audit WHERE action='Ticket-System gewählt'").First());

        var list = await admin.GetFromJsonAsync<JsonElement>("/api/heat/changes");
        var row = list.GetProperty("changes").EnumerateArray().First(c => c.GetProperty("number").GetString() == "30001");
        Assert.Equal("ServiceNow", row.GetProperty("toolName").GetString());

        // Eine Datei aus einem anderen Tool lässt sich trotzdem lesen (z. B. ein Kunde mit Ivanti).
        var ivanti = new ByteArrayContent(Encoding.UTF8.GetBytes("ChangeNumber;Status;Subject\n47999;Approved;Alt\n"));
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/heat/import?name=changes.csv&commit=true&tool=ivanti", ivanti)).StatusCode);
        Assert.Equal("ivanti", app.Strings("SELECT tool FROM heat_changes WHERE number='47999'").Single());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync("/api/heat/import?name=x.csv&tool=gibtsnicht", new ByteArrayContent([1]))).StatusCode);

        // ServiceNow-Anbindung mit neuem Schlüssel: jetzt eingerichtet.
        (await admin.PutAsJsonAsync("/api/heat", new { variant = "Cloud", host = "firma.service-now.com", apiKey = "SN-KEY", auth = "apikey" })).EnsureSuccessStatusCode();
        st = await admin.GetFromJsonAsync<JsonElement>("/api/heat");
        Assert.True(st.GetProperty("configured").GetBoolean());
        Assert.Equal("servicenow", st.GetProperty("apiTool").GetString());
        Assert.DoesNotContain("SN-KEY", st.GetRawText());

        // Jira: Projektschlüssel wird geprüft.
        (await admin.PutAsJsonAsync("/api/heat/tool", new { tool = "jira" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/heat", new { variant = "Cloud", host = "firma.atlassian.net", apiKey = "t", user = "svc@firma.ch", project = "it sm" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/heat", new { variant = "Cloud", host = "jira.firma.ch", apiKey = "t", user = "svc@firma.ch", project = "ITSM" })).StatusCode);
        (await admin.PutAsJsonAsync("/api/heat", new { variant = "Cloud", host = "firma.atlassian.net", apiKey = "t", user = "svc@firma.ch", project = "itsm" })).EnsureSuccessStatusCode();
        st = await admin.GetFromJsonAsync<JsonElement>("/api/heat");
        Assert.Equal("ITSM", st.GetProperty("project").GetString());
        Assert.True(st.GetProperty("configured").GetBoolean());
        // Anderer Benutzer ohne neues Token: abgelehnt, das Token gehört zum Konto.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/heat", new { user = "fremd@firma.ch" })).StatusCode);

        // «Anderes Tool»: Spalten zuordnen, dann importieren.
        (await admin.PutAsJsonAsync("/api/heat/tool", new { tool = "other", columns = new { number = "Ticket-Nr.", status = "Zustand", subject = "Titel", kind = "" } })).EnsureSuccessStatusCode();
        var other = new ByteArrayContent(Encoding.UTF8.GetBytes("Ticket-Nr.;Zustand;Titel\nT-501;Freigegeben;Server\n"));
        var o = await admin.PostAsync("/api/heat/import?name=changes.csv&commit=true", other);
        Assert.Equal(HttpStatusCode.OK, o.StatusCode);
        Assert.Equal("other", app.Strings("SELECT tool FROM heat_changes WHERE number='501'").Single());

        var autor = app.As("itsm-autor", "Autor");
        Assert.Equal(HttpStatusCode.Forbidden, (await autor.PutAsJsonAsync("/api/heat/tool", new { tool = "jira" })).StatusCode);
    }
}
