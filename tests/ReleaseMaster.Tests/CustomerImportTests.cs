using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

public sealed class CustomerImportTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static CustomerImportRequest Req(string[] header, params string[][] rows)
    {
        var s = CustomerImport.Suggest(header).Select(x => x.Field).ToArray();
        return new("Test.xlsx", [new("Kontakte", header, rows.ToList(), Enumerable.Range(2, rows.Length).ToArray(), s)], "it");
    }

    [Fact]
    public void Vorschlag_erkennt_eigene_Vorlage_und_Heat_Export()
    {
        Assert.Equal([CustomerImport.FCustomer, CustomerImport.FName, CustomerImport.FEmail, CustomerImport.FAudience, CustomerImport.FRole],
            CustomerImport.Suggest(["Kunde", "Name", "E-Mail", "Zielgruppe", "Rolle"]).Select(x => x.Field));
        var heat = CustomerImport.Suggest(["Customer", "Organization", "First Name", "Last Name", "Email", "Phone", "Title", "Department", "Status"]).Select(x => x.Field).ToArray();
        Assert.Equal([CustomerImport.Skip, CustomerImport.FCustomer, CustomerImport.FFirst, CustomerImport.FLast, CustomerImport.FEmail, CustomerImport.Skip, CustomerImport.FRole, CustomerImport.Skip, CustomerImport.Skip], heat);
        Assert.True(CustomerImport.LooksLikeContacts(["Customer", "Organization", "First Name", "Last Name", "Email"]));
        Assert.False(CustomerImport.LooksLikeContacts(["Titel", "Beschreibung", "Kunde"]));
    }

    [Fact]
    public async Task Import_legt_Kunden_und_Kontakte_an_und_ist_wiederholbar()
    {
        var admin = app.Admin();
        var req = new
        {
            file = "Heat.xlsx", defaultAudience = "fach",
            tables = new[] { new { name = "Data", header = new[] { "Customer", "Organization", "First Name", "Last Name", "Email", "Title" },
                rows = new[] { new[] { "x1", "Importbank AG", "Anna", "Test", "anna@importbank.example", "Betrieb" }, new[] { "x2", "Importbank AG", "Ben", "Muster", "kaputt", "" }, new[] { "x3", "Zweitbank", "", "", "", "" } },
                lines = new[] { 2, 3, 4 }, mapping = new[] { "Nicht übernehmen", "Kunde", "Kontakt: Vorname", "Kontakt: Nachname", "E-Mail", "Rolle" } } },
        };
        var pv = await (await admin.PostAsJsonAsync("/api/customers/import/preview", req)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, pv.GetProperty("newCustomers").GetInt32());
        Assert.Equal(1, pv.GetProperty("newContacts").GetInt32());
        Assert.Equal(1, pv.GetProperty("errors").GetInt32());
        var before = await admin.GetFromJsonAsync<JsonElement[]>("/api/customers");
        Assert.DoesNotContain(before!, c => c.GetProperty("name").GetString() == "Importbank AG");

        (await admin.PostAsJsonAsync("/api/customers/import/commit", req)).EnsureSuccessStatusCode();
        var list = await admin.GetFromJsonAsync<JsonElement[]>("/api/customers");
        var id = list!.Single(c => c.GetProperty("name").GetString() == "Importbank AG").GetProperty("id").GetInt64();
        var card = await admin.GetFromJsonAsync<JsonElement>($"/api/customers/{id}");
        var contact = Assert.Single(card.GetProperty("contacts").EnumerateArray());
        Assert.Equal("Anna Test", contact.GetProperty("name").GetString());
        Assert.Equal("fach", contact.GetProperty("audience").GetString());
        Assert.Contains("Kunden importiert", await admin.GetStringAsync("/api/audit"));

        var again = await (await admin.PostAsJsonAsync("/api/customers/import/commit", req)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, again.GetProperty("newCustomers").GetInt32());
        Assert.Equal(0, again.GetProperty("newContacts").GetInt32());
        Assert.Single((await admin.GetFromJsonAsync<JsonElement>($"/api/customers/{id}")).GetProperty("contacts").EnumerateArray());
    }

    [Fact]
    public async Task Eigene_Vorlage_aktualisiert_Kurzname_und_erkennt_Kunde_am_Heat_Namen()
    {
        var admin = app.Admin();
        var csv = "Kunde;Kurzname;Name in Heat;Notizen\nVorlagebank AG;VB;Vorlage Bank;Wichtig\n";
        var read = await admin.PostAsync("/api/customers/import/read?name=Kunden.csv", new StringContent(csv, Encoding.UTF8, "text/csv"));
        read.EnsureSuccessStatusCode();
        var t = (await read.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tables")[0];
        Assert.True(t.GetProperty("usable").GetBoolean());
        var req = new { file = "Kunden.csv", tables = new[] { new { name = "x", header = new[] { "Kunde", "Kurzname", "Name in Heat", "Notizen" }, rows = new[] { new[] { "Vorlagebank AG", "VB", "Vorlage Bank", "Wichtig" } }, lines = new[] { 2 }, mapping = new[] { "Kunde", "Kurzname", "Name im Ticket-System", "Notizen" } } } };
        (await admin.PostAsJsonAsync("/api/customers/import/commit", req)).EnsureSuccessStatusCode();
        var req2 = new { file = "K2.csv", tables = new[] { new { name = "x", header = new[] { "Kunde", "Name", "E-Mail" }, rows = new[] { new[] { "Vorlage Bank", "Carl", "carl@vb.example" } }, lines = new[] { 2 }, mapping = new[] { "Kunde", "Kontakt: Name", "E-Mail" } } } };
        var r2 = await (await admin.PostAsJsonAsync("/api/customers/import/commit", req2)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, r2.GetProperty("newCustomers").GetInt32());
        Assert.Equal(1, r2.GetProperty("newContacts").GetInt32());
        Assert.Equal(HttpStatusCode.Forbidden, (await app.As("leser", "Leser").PostAsJsonAsync("/api/customers/import/commit", req)).StatusCode);
    }

    [Fact]
    public async Task Kunde_loeschen_nur_ohne_Anhang_und_mit_Auskunft()
    {
        var admin = app.Admin();
        var leer = await Flow.Id(await admin.PostAsJsonAsync("/api/customers", new { name = "Leerbank" }));
        await Flow.Release(admin, "Voll 1", "2027-03-01", "Vollbank");
        var voll = (await admin.GetFromJsonAsync<JsonElement[]>("/api/customers"))!.Single(c => c.GetProperty("name").GetString() == "Vollbank").GetProperty("id").GetInt64();
        var card = await admin.GetFromJsonAsync<JsonElement>($"/api/customers/{voll}");
        Assert.Equal(1, card.GetProperty("usage").GetProperty("releases").GetInt32());
        var no = await admin.DeleteAsync($"/api/customers/{voll}");
        Assert.Equal(HttpStatusCode.Conflict, no.StatusCode);
        Assert.Contains("1 Releases", await no.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await app.As("autor", "Autor").DeleteAsync($"/api/customers/{leer}")).StatusCode);
        (await admin.DeleteAsync($"/api/customers/{leer}")).EnsureSuccessStatusCode();
        Assert.Contains("Kunde gelöscht", await admin.GetStringAsync("/api/audit"));
        // Die Karte kommt von selbst nicht zurück.
        Assert.DoesNotContain((await admin.GetFromJsonAsync<JsonElement[]>("/api/customers"))!, c => c.GetProperty("name").GetString() == "Leerbank");
    }
}

public sealed class OwnerSuggestionTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Verantwortliche_Vorschlaege_nennen_zuerst_Kontakte_des_Kunden()
    {
        var admin = app.Admin();
        var a = await Flow.Id(await admin.PostAsJsonAsync("/api/customers", new { name = "Vorschlagbank" }));
        var b = await Flow.Id(await admin.PostAsJsonAsync("/api/customers", new { name = "Andere Bank" }));
        (await admin.PostAsJsonAsync($"/api/customers/{a}/contacts", new { name = "Zora Eigen", email = "z@vb.example", audience = "it", role = "Betrieb" })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync($"/api/customers/{b}/contacts", new { name = "Yan Fremd", email = "y@ab.example", audience = "it" })).EnsureSuccessStatusCode();
        var rid = await Flow.Release(admin, "Vorschlag 1", "2027-04-01", "Vorschlagbank");
        var list = (await admin.GetFromJsonAsync<System.Text.Json.JsonElement[]>($"/api/releases/{rid}/owner-suggestions"))!;
        Assert.Equal("Zora Eigen", list[0].GetProperty("name").GetString());
        Assert.Contains("Betrieb", list[0].GetProperty("detail").GetString());
        Assert.Contains(list, x => x.GetProperty("name").GetString() == "Yan Fremd");
        Assert.True(Array.FindIndex(list, x => x.GetProperty("name").GetString() == "Yan Fremd") > 0);
    }
}
