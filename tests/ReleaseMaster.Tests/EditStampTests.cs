using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ReleaseMaster.Tests;

/// <summary>Überschreibschutz für Applikationen und Kundenkartei (Optimierung 2).</summary>
public sealed class EditStampTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static object App(string name, string owner, string? stamp) => new
    {
        name, customer = "Stempel Bank", version = "1.0", owner, criticality = "", status = "Aktiv", vendor = "", dataClass = "",
        operatingHours = "", description = "", extra = new Dictionary<string, string>(), stamp,
    };

    private static async Task<long> Id(HttpResponseMessage r)
    {
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
    }

    [Fact]
    public async Task Zweite_Person_ueberschreibt_Applikation_nicht_still()
    {
        var anna = app.Admin();
        var id = await Id(await anna.PostAsJsonAsync("/api/apps", App("Stempel CRM", "Anna", null)));
        var ben = app.As("stempel-ben", "Autor");
        // Beide öffnen dieselbe Applikation.
        var stampAnna = (await anna.GetFromJsonAsync<JsonElement>($"/api/apps/{id}")).GetProperty("stamp").GetString();
        var stampBen = (await ben.GetFromJsonAsync<JsonElement>($"/api/apps/{id}")).GetProperty("stamp").GetString();
        Assert.Equal(stampAnna, stampBen);

        (await anna.PutAsJsonAsync($"/api/apps/{id}", App("Stempel CRM", "Anna neu", stampAnna))).EnsureSuccessStatusCode();
        var r = await ben.PutAsJsonAsync($"/api/apps/{id}", App("Stempel CRM", "Ben", stampBen));
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("conflict").GetBoolean());
        Assert.Contains("inzwischen geändert", body.GetProperty("message").GetString());
        Assert.Equal("Anna neu", (await anna.GetFromJsonAsync<JsonElement>($"/api/apps/{id}")).GetProperty("owner").GetString());

        // Mit dem neuen Stand geht es.
        var fresh = (await ben.GetFromJsonAsync<JsonElement>($"/api/apps/{id}")).GetProperty("stamp").GetString();
        Assert.NotEqual(stampBen, fresh);
        (await ben.PutAsJsonAsync($"/api/apps/{id}", App("Stempel CRM", "Ben", fresh))).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Ohne_Stempel_wird_wie_bisher_gespeichert()
    {
        var a = app.Admin();
        var id = await Id(await a.PostAsJsonAsync("/api/apps", App("Stempel Skript", "A", null)));
        (await a.PutAsJsonAsync($"/api/apps/{id}", App("Stempel Skript", "B", null))).EnsureSuccessStatusCode();
        (await a.PutAsJsonAsync($"/api/apps/{id}", App("Stempel Skript", "C", null))).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Kundenkartei_hat_denselben_Schutz()
    {
        var admin = app.Admin();
        var id = await Id(await admin.PostAsJsonAsync("/api/customers", new { name = "Stempel Kunde AG" }));
        var stamp = (await admin.GetFromJsonAsync<JsonElement>($"/api/customers/{id}")).GetProperty("stamp").GetString();
        (await admin.PutAsJsonAsync($"/api/customers/{id}", new { shortName = "Erst", stamp })).EnsureSuccessStatusCode();
        var r = await admin.PutAsJsonAsync($"/api/customers/{id}", new { shortName = "Zweit", stamp });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        var now = await admin.GetFromJsonAsync<JsonElement>($"/api/customers/{id}");
        Assert.Equal("Erst", now.GetProperty("summary").GetProperty("shortName").GetString());
        (await admin.PutAsJsonAsync($"/api/customers/{id}", new { shortName = "Zweit", stamp = now.GetProperty("stamp").GetString() })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Oberflaeche_schickt_den_Stempel_mit()
    {
        var js = await Frontend.AppJs(app.CreateClient());
        Assert.Contains("body.stamp = a.stamp", js);
        Assert.Contains("stamp: c.stamp", js);
        Assert.Contains("async function editConflict", js);
    }
}
