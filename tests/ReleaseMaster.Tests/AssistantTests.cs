using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace ReleaseMaster.Tests;

/// <summary>Kleiner Ersatz für einen lokalen Sprachmodell-Server mit OpenAI-kompatibler Schnittstelle.</summary>
public sealed class FakeModel : IDisposable
{
    private HttpListener _l = new();
    public string Url { get; }
    public string? LastBody { get; private set; }
    public string Answer { get; set; } = "Ab Samstag sind alle Verbindungen besser geschützt. Für die meisten ändert sich nichts. Grüße";

    public FakeModel()
    {
        // Freien Port suchen: Ein zufälliger kann schon belegt sein (kurzlebige Ports vieler Verbindungen).
        for (var attempt = 0; ; attempt++)
        {
            var port = Random.Shared.Next(20000, 40000);
            Url = $"http://127.0.0.1:{port}/v1";
            _l = new HttpListener();
            _l.Prefixes.Add($"http://127.0.0.1:{port}/");
            try { _l.Start(); break; }
            catch (HttpListenerException) when (attempt < 20) { _l.Close(); }
        }
        _ = Task.Run(async () =>
        {
            while (_l.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await _l.GetContextAsync(); } catch { return; }
                LastBody = await new StreamReader(ctx.Request.InputStream).ReadToEndAsync();
                var json = JsonSerializer.Serialize(new { choices = new[] { new { message = new { role = "assistant", content = Answer } } } });
                var bytes = Encoding.UTF8.GetBytes(json);
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        });
    }

    public void Dispose() { _l.Stop(); _l.Close(); }
}

public sealed class AssistantTests(AppFactory app) : IClassFixture<AppFactory>
{
    private async Task<long> Entry()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Assistent " + Guid.NewGuid().ToString("N")[..6]);
        return await Flow.Entry(admin, rid);
    }

    private Task Configure(string url, string model = "llama3.1") =>
        app.Admin().PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Assistant:Url"] = url, ["Assistant:Model"] = model });

    [Fact]
    public async Task Ohne_Einstellung_503()
    {
        await Configure("");
        var eid = await Entry();
        var r = await app.Admin().PostAsJsonAsync($"/api/entries/{eid}/suggest", new { audience = "fach" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Contains("nicht eingerichtet", await r.Content.ReadAsStringAsync());
        Assert.False((await app.Admin().GetFromJsonAsync<JsonElement>("/api/assistant")).GetProperty("configured").GetBoolean());
    }

    [Fact]
    public async Task Vorschlag_aus_lokalem_Modell_ohne_scharfes_s()
    {
        using var model = new FakeModel();
        await Configure(model.Url);
        try
        {
            var eid = await Entry();
            var r = await app.Admin().PostAsJsonAsync($"/api/entries/{eid}/suggest", new { audience = "fach" });
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var text = (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("text").GetString()!;
            Assert.EndsWith("Grüsse", text);
            Assert.Contains("TLS 1.2 wird abgelehnt", model.LastBody);
            Assert.Contains("llama3.1", model.LastBody);
            Assert.Contains("Fachbereich", model.LastBody);
            // Nichts wird ohne «Übernehmen» gespeichert.
            Assert.Equal("Sicherere Verbindungen.", (await app.Admin().GetFromJsonAsync<JsonElement>($"/api/entries/{eid}")).GetProperty("textBusiness").GetString());
        }
        finally { await Configure(""); }
    }

    [Fact]
    public async Task Unbekannte_Zielgruppe_400()
    {
        var eid = await Entry();
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Admin().PostAsJsonAsync($"/api/entries/{eid}/suggest", new { audience = "it" })).StatusCode);
    }

    [Fact]
    public async Task Server_nicht_erreichbar_503()
    {
        await Configure("http://127.0.0.1:9/v1");
        try
        {
            var eid = await Entry();
            var r = await app.Admin().PostAsJsonAsync($"/api/entries/{eid}/suggest", new { audience = "mgmt" });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
            Assert.Contains("nicht erreichbar", await r.Content.ReadAsStringAsync());
        }
        finally { await Configure(""); }
    }

    [Fact]
    public async Task Leser_darf_keinen_Vorschlag_holen()
    {
        var eid = await Entry();
        Assert.Equal(HttpStatusCode.Forbidden, (await app.As("as-leser", "Leser").PostAsJsonAsync($"/api/entries/{eid}/suggest", new { audience = "fach" })).StatusCode);
    }
}
