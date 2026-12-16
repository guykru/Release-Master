using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ReleaseMaster.Tests;

/// <summary>Einstellungen › Nutzung: zählt Funktionen aus dem Audit-Trail, nur für Administratoren.</summary>
public sealed class UsageTests
{
    [Fact]
    public async Task Zaehlt_genutzte_Funktionen_und_nennt_unbenutzte()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Nutzung");
        await Flow.Id(await admin.PostAsJsonAsync($"/api/releases/{rid}/entries", new { category = "Neu", title = "A" }));
        await Flow.Id(await admin.PostAsJsonAsync($"/api/releases/{rid}/entries", new { category = "Neu", title = "B" }));

        var u = await admin.GetFromJsonAsync<JsonElement>("/api/admin/usage?days=30");
        Assert.Equal(30, u.GetProperty("days").GetInt32());
        var rows = u.GetProperty("features").EnumerateArray().ToList();
        var entries = rows.Single(r => r.GetProperty("name").GetString() == "Einträge erfassen und bearbeiten");
        Assert.Equal(2, entries.GetProperty("count").GetInt32());
        Assert.Equal(1, entries.GetProperty("people").GetInt32());
        Assert.NotEqual("", entries.GetProperty("lastUsed").GetString());
        var never = rows.Single(r => r.GetProperty("name").GetString() == "Prüfer-Links für externe Prüfer");
        Assert.Equal(0, never.GetProperty("count").GetInt32());
        Assert.Equal("", never.GetProperty("lastUsed").GetString());
        // Meistgenutzte zuerst.
        Assert.Equal("Einträge erfassen und bearbeiten", rows[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task Nur_fuer_Administratoren()
    {
        using var app = new AppFactory();
        var author = app.As("autorin", "Autor");
        Assert.Equal(HttpStatusCode.Forbidden, (await author.GetAsync("/api/admin/usage")).StatusCode);
    }

    [Fact]
    public void Jede_Funktion_hat_einen_Namen_und_Aktionen() =>
        Assert.All(ReleaseMaster.Domain.Usage.Features, f => { Assert.NotEmpty(f.Name); Assert.NotEmpty(f.Actions); });
}
