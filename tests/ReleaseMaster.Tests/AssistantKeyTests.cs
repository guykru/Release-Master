using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace ReleaseMaster.Tests;

/// <summary>Ersatz für Anthropic und OpenAI: merkt sich Pfad, Kopfzeilen und Inhalt jeder Anfrage.</summary>
public sealed class FakeProvider : IDisposable
{
    private HttpListener _l = new();
    public string Url { get; }
    public List<(string Path, Dictionary<string, string> Headers, string Body)> Requests { get; } = [];
    public string Answer { get; set; } = "Ab Samstag ist alles schneller. Grüße";

    public FakeProvider()
    {
        // Freien Port suchen: Der zufällige liegt im Bereich der kurzlebigen Ports und kann belegt sein (viele
        // Verbindungen ohne Pool, z. B. bei den Tests gegen SQL Server).
        for (var attempt = 0; ; attempt++)
        {
            var port = Random.Shared.Next(40001, 60000);
            Url = $"http://127.0.0.1:{port}";
            _l = new HttpListener();
            _l.Prefixes.Add(Url + "/");
            try { _l.Start(); break; }
            catch (HttpListenerException) when (attempt < 20) { _l.Close(); }
        }
        _ = Task.Run(async () =>
        {
            while (_l.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await _l.GetContextAsync(); } catch { return; }
                var body = await new StreamReader(ctx.Request.InputStream).ReadToEndAsync();
                var headers = ctx.Request.Headers.AllKeys.Where(k => k is not null).ToDictionary(k => k!.ToLowerInvariant(), k => ctx.Request.Headers[k]!);
                lock (Requests) Requests.Add((ctx.Request.Url!.AbsolutePath, headers, body));
                if (body.Contains("gibt-es-nicht"))
                {
                    // Wie Anthropic und OpenAI bei einem unbekannten Modell.
                    var err = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { type = "error", error = new { type = "not_found_error", message = "model: gibt-es-nicht" } }));
                    ctx.Response.StatusCode = 404;
                    ctx.Response.ContentType = "application/json";
                    await ctx.Response.OutputStream.WriteAsync(err);
                    ctx.Response.Close();
                    continue;
                }
                object answer = ctx.Request.Url.AbsolutePath.EndsWith("/messages")
                    ? new
                    {
                        id = "msg_test", type = "message", role = "assistant", model = "claude-opus-5-5",
                        content = new[] { new { type = "text", text = Answer } },
                        stop_reason = "end_turn", stop_sequence = (string?)null,
                        usage = new { input_tokens = 10, output_tokens = 10 },
                    }
                    : new { choices = new[] { new { message = new { role = "assistant", content = Answer } } } };
                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(answer));
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        });
    }

    public (string Path, Dictionary<string, string> Headers, string Body) Last { get { lock (Requests) return Requests[^1]; } }

    public void Dispose() { _l.Stop(); _l.Close(); }
}

/// <summary>Eigene App, deren Anthropic- und OpenAI-Adresse auf den Ersatz zeigt (nur auf 127.0.0.1 erlaubt).</summary>
public sealed class ProviderApp : IDisposable
{
    public FakeProvider Fake { get; } = new();
    public AppFactory App { get; }

    public ProviderApp()
    {
        Environment.SetEnvironmentVariable("Assistant__ClaudeBaseUrl", Fake.Url);
        Environment.SetEnvironmentVariable("Assistant__OpenAIBaseUrl", Fake.Url + "/v1");
        try { App = new AppFactory(); }
        finally
        {
            Environment.SetEnvironmentVariable("Assistant__ClaudeBaseUrl", null);
            Environment.SetEnvironmentVariable("Assistant__OpenAIBaseUrl", null);
        }
    }

    public void Dispose() { App.Dispose(); Fake.Dispose(); }
}

public sealed class AssistantKeyTests(ProviderApp p) : IClassFixture<ProviderApp>
{
    private const string AdminKey = "sk-ant-api03-ADMIN-geheim-0123456789abcdef";
    private const string AuthorKey = "sk-ant-api03-AUTOR-geheim-0123456789abcdef";
    private AppFactory App => p.App;

    private async Task<long> Entry()
    {
        var admin = App.Admin();
        var rid = await Flow.Release(admin, "KI " + Guid.NewGuid().ToString("N")[..6]);
        return await Flow.Entry(admin, rid);
    }

    private async Task Setup(string provider, string model = "claude-opus-5-5", string url = "", string org = "", bool keepKeys = false)
    {
        if (!keepKeys) App.Sql("DELETE FROM assistant_keys");
        var r = await App.Admin().PutAsJsonAsync("/api/settings", new Dictionary<string, string>
        {
            ["Assistant:Provider"] = provider, ["Assistant:Model"] = model, ["Assistant:Url"] = url, ["Assistant:OpenAIOrg"] = org,
        });
        r.EnsureSuccessStatusCode();
    }

    private static Task<HttpResponseMessage> Suggest(HttpClient c, long eid) => c.PostAsJsonAsync($"/api/entries/{eid}/suggest", new { audience = "fach" });

    [Fact]
    public async Task Claude_mit_eigenem_Schluessel_und_Audit_ohne_Inhalt()
    {
        await Setup("Claude");
        var admin = App.Admin();
        var eid = await Entry();

        // Ohne eigenen Schlüssel kein Vorschlag, auch nicht für Administratoren.
        var r = await Suggest(admin, eid);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Contains("Mein Konto", await r.Content.ReadAsStringAsync());
        Assert.Equal("fehlt", (await admin.GetFromJsonAsync<JsonElement>("/api/assistant")).GetProperty("key").GetString());

        (await admin.PutAsJsonAsync("/api/assistant/my-key", new { key = AdminKey })).EnsureSuccessStatusCode();
        r = await Suggest(admin, eid);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.EndsWith("Grüsse", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("text").GetString());

        var last = p.Fake.Last;
        Assert.Equal("/v1/messages", last.Path);
        Assert.Equal("Bearer " + AdminKey, last.Headers["authorization"]); // das SDK schickt den Schlüssel als Bearer
        Assert.Contains("claude-opus-5-5", last.Body);
        Assert.Contains("TLS 1.2 wird abgelehnt", last.Body);

        var audit = await admin.GetStringAsync("/api/audit");
        Assert.Contains("Assistent genutzt", audit);
        Assert.Contains("Eigenen KI-Schlüssel hinterlegt", audit);
        Assert.DoesNotContain(AdminKey, audit);
    }

    [Fact]
    public async Task Schluessel_ist_nie_lesbar_und_nicht_im_Klartext_gespeichert()
    {
        await Setup("Claude");
        var admin = App.Admin();
        (await admin.PutAsJsonAsync("/api/assistant/my-key", new { key = AdminKey })).EnsureSuccessStatusCode();
        Assert.DoesNotContain(AdminKey, await admin.GetStringAsync("/api/settings"));
        Assert.DoesNotContain(AdminKey, await admin.GetStringAsync("/api/assistant"));
        Assert.Equal(0, App.ScalarLong($"SELECT COUNT(*) FROM assistant_keys WHERE value LIKE '%{AdminKey}%'"));
        Assert.Equal(0, App.ScalarLong($"SELECT COUNT(*) FROM settings WHERE value LIKE '%{AdminKey}%'"));
        // Über die allgemeinen Einstellungen lässt sich kein Schlüssel setzen.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Assistant:Key"] = "x" })).StatusCode);
    }

    [Fact]
    public async Task Jede_Person_nutzt_nur_ihren_eigenen_Schluessel()
    {
        await Setup("Claude");
        var admin = App.Admin();
        var author = App.As("ki-autor", "Autor");
        var eid = await Entry();
        (await admin.PutAsJsonAsync("/api/assistant/my-key", new { key = AdminKey })).EnsureSuccessStatusCode();

        // Der Schlüssel des Administrators hilft der Autorin nicht.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Suggest(author, eid)).StatusCode);

        (await author.PutAsJsonAsync("/api/assistant/my-key", new { key = AuthorKey })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await Suggest(author, eid)).StatusCode);
        Assert.Equal("Bearer " + AuthorKey, p.Fake.Last.Headers["authorization"]);
        Assert.Equal(HttpStatusCode.OK, (await Suggest(admin, eid)).StatusCode);
        Assert.Equal("Bearer " + AdminKey, p.Fake.Last.Headers["authorization"]);

        // Löschen trifft nur den eigenen Schlüssel.
        (await author.DeleteAsync("/api/assistant/my-key")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Suggest(author, eid)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Suggest(admin, eid)).StatusCode);
    }

    [Fact]
    public async Task Kopierter_Schluessel_einer_anderen_Person_ist_wertlos()
    {
        await Setup("Claude");
        var admin = App.Admin();
        var other = App.As("ki-kopie", "Autor");
        (await admin.PutAsJsonAsync("/api/assistant/my-key", new { key = AdminKey })).EnsureSuccessStatusCode();
        // Jemand mit Zugriff auf die Datenbank kopiert den verschlüsselten Wert in die Zeile einer anderen Person.
        App.Sql("DELETE FROM assistant_keys WHERE user_id=(SELECT id FROM users WHERE login='ki-kopie')");
        App.Sql("INSERT INTO assistant_keys(user_id, provider, value, updated_at) " +
                "SELECT (SELECT id FROM users WHERE login='ki-kopie'), provider, value, updated_at FROM assistant_keys WHERE user_id=(SELECT id FROM users WHERE login='admin')");
        Assert.Equal("unlesbar", (await other.GetFromJsonAsync<JsonElement>("/api/assistant")).GetProperty("key").GetString());
        var eid = await Entry();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Suggest(other, eid)).StatusCode);
    }

    [Fact]
    public async Task Anbieterwechsel_schickt_alten_Schluessel_nicht_weiter()
    {
        await Setup("Claude");
        var admin = App.Admin();
        (await admin.PutAsJsonAsync("/api/assistant/my-key", new { key = AdminKey })).EnsureSuccessStatusCode();
        await Setup("OpenAI", "gpt-test", org: "org-firma123", keepKeys: true);
        Assert.Equal("fehlt", (await admin.GetFromJsonAsync<JsonElement>("/api/assistant")).GetProperty("key").GetString());
        var eid = await Entry();
        var before = p.Fake.Requests.Count;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Suggest(admin, eid)).StatusCode);
        Assert.Equal(before, p.Fake.Requests.Count);
    }

    [Fact]
    public async Task OpenAI_nur_mit_Organisation_der_Firma()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await App.Admin().PutAsJsonAsync("/api/settings", new Dictionary<string, string>
            { ["Assistant:Provider"] = "OpenAI", ["Assistant:OpenAIOrg"] = "privat" })).StatusCode);
        await Setup("OpenAI", "gpt-test", org: "org-firma123");
        var admin = App.Admin();
        (await admin.PutAsJsonAsync("/api/assistant/my-key", new { key = "sk-proj-0123456789abcdefghij" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await Suggest(admin, await Entry())).StatusCode);
        var last = p.Fake.Last;
        Assert.Equal("/v1/chat/completions", last.Path);
        Assert.Equal("Bearer sk-proj-0123456789abcdefghij", last.Headers["authorization"]);
        Assert.Equal("org-firma123", last.Headers["openai-organization"]);
    }

    [Fact]
    public async Task Azure_nur_mit_Azure_Adresse()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await App.Admin().PutAsJsonAsync("/api/settings", new Dictionary<string, string>
            { ["Assistant:Provider"] = "AzureOpenAI", ["Assistant:Url"] = "https://boese.example.com" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await App.Admin().PutAsJsonAsync("/api/settings", new Dictionary<string, string>
            { ["Assistant:Provider"] = "AzureOpenAI", ["Assistant:Url"] = "http://firma.openai.azure.com" })).StatusCode);
        await Setup("AzureOpenAI", "gpt-firma", "https://firma.openai.azure.com");
        Assert.True((await App.Admin().GetFromJsonAsync<JsonElement>("/api/assistant")).GetProperty("setup").GetBoolean());
    }

    [Fact]
    public async Task Unsinniger_Schluessel_und_Lokal_ohne_Schluessel()
    {
        await Setup("Claude");
        Assert.Equal(HttpStatusCode.BadRequest, (await App.Admin().PutAsJsonAsync("/api/assistant/my-key", new { key = "kurz" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await App.Admin().PutAsJsonAsync("/api/assistant/my-key", new { key = "sk-ant mit leerzeichen 0123456789" })).StatusCode);
        await Setup("Lokal", "llama3.1", "");
        Assert.Equal(HttpStatusCode.BadRequest, (await App.Admin().PutAsJsonAsync("/api/assistant/my-key", new { key = AdminKey })).StatusCode);
        Assert.Equal("nicht nötig", (await App.Admin().GetFromJsonAsync<JsonElement>("/api/assistant")).GetProperty("key").GetString());
    }

    [Fact]
    public async Task Anzeigename_wird_als_genaue_Kennung_gespeichert()
    {
        await Setup("Claude", "Claude Opus 5.5");
        var admin = App.Admin();
        Assert.Equal("claude-opus-5-5", (await admin.GetFromJsonAsync<JsonElement>("/api/assistant")).GetProperty("model").GetString());

        // Ein alter Wert, der noch als Anzeigename in der Datenbank steht, wird beim Laden umgewandelt.
        App.Sql("UPDATE settings SET value='Claude Sonnet 5.5' WHERE key='Assistant:Model'");
        Assert.Equal("claude-sonnet-5-5", (await admin.GetFromJsonAsync<JsonElement>("/api/assistant")).GetProperty("model").GetString());

        // Bei Azure ist es der Name der Bereitstellung: der bleibt, wie er ist.
        await Setup("AzureOpenAI", "GPT Firma", "https://firma.openai.azure.com");
        Assert.Equal("GPT Firma", (await admin.GetFromJsonAsync<JsonElement>("/api/assistant")).GetProperty("model").GetString());
    }

    [Fact]
    public async Task Unbekanntes_Modell_gibt_verstaendliche_Meldung()
    {
        await Setup("Claude", "claude-gibt-es-nicht");
        var admin = App.Admin();
        (await admin.PutAsJsonAsync("/api/assistant/my-key", new { key = AdminKey })).EnsureSuccessStatusCode();
        var r = await admin.PostAsync("/api/assistant/test", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        var text = await r.Content.ReadAsStringAsync();
        Assert.Contains("kennt das Modell", text);
        Assert.Contains("claude-opus-5-5", text);

        await Setup("OpenAI", "gpt-gibt-es-nicht", org: "org-firma123");
        (await admin.PutAsJsonAsync("/api/assistant/my-key", new { key = AdminKey })).EnsureSuccessStatusCode();
        r = await admin.PostAsync("/api/assistant/test", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Contains("kennt das Modell", await r.Content.ReadAsStringAsync());
    }
}
