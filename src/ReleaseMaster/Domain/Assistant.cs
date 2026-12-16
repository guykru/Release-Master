using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;
using Microsoft.AspNetCore.DataProtection;
using ReleaseMaster.Api;

namespace ReleaseMaster.Domain;

public sealed class AssistantException(string message) : Exception(message);

/// <summary>Wer die Texte formuliert. Ausser «Lokal» sind das geschäftliche Konten bei einem KI-Anbieter.</summary>
public static class AssistantProviders
{
    public const string Local = "Lokal", Claude = "Claude", Azure = "AzureOpenAI", OpenAI = "OpenAI";
    public static readonly string[] All = [Local, Claude, Azure, OpenAI];
    public const string ClaudeUrl = "https://api.anthropic.com", OpenAIUrl = "https://api.openai.com/v1";

    /// <summary>Endungen der Adressen von Azure OpenAI und Azure AI Foundry. Nur Ressourcen im Azure-Mandanten der Firma.</summary>
    public static readonly string[] AzureHosts = [".openai.azure.com", ".cognitiveservices.azure.com", ".services.ai.azure.com"];

    public static bool IsAzureHost(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https"
        && AzureHosts.Any(h => u.Host.EndsWith(h, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Modelle zur Auswahl je Anbieter und Umwandlung von Anzeigenamen in die genaue Kennung.
/// Muss zu MODEL_CHOICES in wwwroot/js/11-verwaltung.js passen.</summary>
public static class AssistantModels
{
    public static readonly string[] Claude = ["claude-opus-5-5", "claude-sonnet-5-5", "claude-haiku-5-5", "claude-fable-5-2"];
    public static readonly string[] OpenAI = ["gpt-6.2-astra", "gpt-6.2-sol", "gpt-6-luna"];

    /// <summary>Macht aus einem Anzeigenamen wie «Claude Opus 5.5» die Kennung «claude-opus-5-5». Bei Azure (Name der
    /// Bereitstellung) und beim eigenen Netz bleibt der Wert, wie er ist.</summary>
    public static string Normalize(string provider, string model)
    {
        var m = model.Trim();
        if (m.Length == 0) return m;
        if (provider == AssistantProviders.Claude)
        {
            m = System.Text.RegularExpressions.Regex.Replace(m.ToLowerInvariant(), @"[\s._]+", "-").Trim('-');
            return m.StartsWith("claude-", StringComparison.Ordinal) || m.Length == 0 ? m : "claude-" + m;
        }
        if (provider == AssistantProviders.OpenAI)
            return System.Text.RegularExpressions.Regex.Replace(m.ToLowerInvariant(), @"\s+", "-");
        return m;
    }
}

/// <summary>
/// Formuliert Texte je Zielgruppe mit einem Sprachmodell: lokal im Netz des Kunden (OpenAI-kompatible Schnittstelle,
/// z. B. Ollama oder vLLM) oder über ein Firmenkonto bei Anthropic (Claude), Azure OpenAI oder OpenAI.
/// Private Konten sind nicht vorgesehen. Jede Person nutzt den Schlüssel ihres eigenen Firmenkontos. Ohne Einrichtung ist der Assistent aus. Es werden keine Texte gespeichert.
/// </summary>
public sealed class Assistant(Db db, IConfiguration cfg, HttpClient http, IDataProtectionProvider dp)
{
    public const string KeyPurpose = "ReleaseMaster.Assistant.UserKey";

    private string S(string key) => AdminApi.Setting(db, cfg, key).Trim();
    public string Provider => AssistantProviders.All.FirstOrDefault(p => p == S("Assistant:Provider")) ?? AssistantProviders.Local;
    public string Model => AssistantModels.Normalize(Provider, S("Assistant:Model"));

    /// <summary>Adresse je Anbieter. Bei Claude und OpenAI fest, damit ein Schlüssel nirgends sonst hingeht.</summary>
    public string Url => Provider switch
    {
        AssistantProviders.Claude => AssistantProviders.ClaudeUrl,
        AssistantProviders.OpenAI => AssistantProviders.OpenAIUrl,
        _ => S("Assistant:Url").TrimEnd('/'),
    };

    /// <summary>Lokal bleiben die Texte im Firmennetz und es braucht keinen Schlüssel. Bei den anderen gehen sie an den
    /// Anbieter, und jede Person arbeitet mit dem Schlüssel ihres eigenen Firmenkontos.</summary>
    public bool Local => Provider == AssistantProviders.Local;

    // ---------- Schlüssel pro Benutzerkonto ----------
    // Jede Person hinterlegt ihren eigenen Schlüssel. Er ist mit einem Zweck verschlüsselt, der ihre Benutzer-ID enthält:
    // Ein Wert, der in die Zeile einer anderen Person kopiert wird, lässt sich dort nicht entschlüsseln. Lesen, setzen und
    // löschen geht nur für das eigene Konto; es gibt keine Schnittstelle, die den Schlüssel einer anderen Person anfasst,
    // auch nicht für Administratoren. Der Schlüssel gilt nur für den Anbieter, für den er hinterlegt wurde.

    /// <summary>Wofür ein Schlüssel gilt. Bei Azure gehört die Adresse dazu: Ändert der Administrator sie, geht kein
    /// Schlüssel an die neue Adresse, bis die Person ihn dort neu hinterlegt.</summary>
    private string Target => Provider == AssistantProviders.Azure ? Provider + " " + Url : Provider;

    private IDataProtector Protector(long userId) => dp.CreateProtector(KeyPurpose, "user:" + userId);

    private (string Provider, string Value)? Stored(long userId) =>
        db.Query("SELECT provider, value FROM assistant_keys WHERE user_id=$a", r => (r.GetString(0), r.GetString(1)), userId)
            .Select(x => ((string, string)?)x).FirstOrDefault();

    /// <summary>Der eigene Schlüssel im Klartext, nur für die Anfrage dieser Person. Null, wenn keiner für den aktuellen
    /// Anbieter hinterlegt ist oder dieser Server ihn nicht entschlüsseln kann (z. B. nach einem Umzug).</summary>
    private string? Key(long userId)
    {
        if (Stored(userId) is not { } s || s.Provider != Target || s.Value.Length == 0) return null;
        try { return Protector(userId).Unprotect(s.Value); }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }

    /// <summary>Stand des eigenen Schlüssels, ohne ihn zu zeigen: fehlt, ok oder unlesbar.</summary>
    public string KeyState(long userId) =>
        Local ? "nicht nötig"
        : Stored(userId) is not { } s || s.Provider != Target ? "fehlt"
        : Key(userId) is null ? "unlesbar" : "ok";

    public void SetKey(Db.Tx tx, long userId, string key) =>
        tx.Upsert("assistant_keys", ["user_id"], ["user_id", "provider", "value", "updated_at"],
            userId, Target, Protector(userId).Protect(key), AppClock.UtcNow.ToString("O"));

    public static void DeleteKey(Db.Tx tx, long userId) => tx.Exec("DELETE FROM assistant_keys WHERE user_id=$a", userId);

    /// <summary>Was der Administrator noch einrichten muss, oder null. Schlüssel gehören nicht dazu.</summary>
    public string? MissingSetup()
    {
        if (Local) return Url.Length == 0 ? "die Adresse des Servers" : null;
        if (Model.Length == 0) return Provider == AssistantProviders.Azure ? "der Name der Bereitstellung (Deployment)" : "der Modellname";
        if (Provider == AssistantProviders.Azure && !AssistantProviders.IsAzureHost(Url)) return "die Adresse der Azure-Ressource";
        if (Provider == AssistantProviders.OpenAI && !S("Assistant:OpenAIOrg").StartsWith("org-", StringComparison.Ordinal)) return "die Organisations-ID des Firmenkontos";
        return null;
    }

    /// <summary>Hilfe beim Import (Spalten zuordnen, Daten bereinigen). Der Administrator kann sie ausschalten.</summary>
    public bool ImportAllowed => S("Assistant:Import") == "an";

    /// <summary>KI-Hilfen, die der Administrator erlaubt (Einstellungen › Assistent). Jede lässt sich einzeln abschalten.</summary>
    public string[] Helpers => AiHelp.Parse(AdminApi.Setting(db, cfg, AiHelp.SettingKey));

    /// <summary>Kann diese Person den Assistenten jetzt nutzen (eingerichtet und, ausser lokal, eigener Schlüssel lesbar)?</summary>
    public bool ReadyFor(long userId) => Configured && KeyState(userId) is "ok" or "nicht nötig";

    /// <summary>Vom Administrator eingerichtet (ohne Blick auf Schlüssel).</summary>
    public bool Configured => !db.IsDemo && MissingSetup() is null;

    /// <summary>Im Demo-Modus ist der Assistent aus: Beispieldaten gehen an keinen Anbieter.</summary>
    public const string DemoOff = "Im Demo-Modus ist der Assistent aus: Aus der Demo geht nichts an einen KI-Anbieter.";

    private static readonly Dictionary<string, string> Goals = new()
    {
        ["fach"] = "Zielgruppe: Fachbereich der Bank. Erkläre ohne IT-Fachbegriffe, was sich für Mitarbeitende und Kunden ändert und ob sie etwas tun müssen. Höchstens drei Sätze.",
        ["mgmt"] = "Zielgruppe: Management. Nenne in ein bis zwei Sätzen Nutzen, Risiko und ob Kunden betroffen sind.",
    };

    /// <summary>Formuliert einen Vorschlag für die angemeldete Person, mit ihrem eigenen Schlüssel.</summary>
    public async Task<string> Suggest(Entry e, string audience, long userId, CancellationToken ct, AiHelp.Masker? masker = null)
    {
        string M(string s) => masker is null ? s : masker.Mask(AiHelp.CutField(s));
        var key = Ready(userId);
        var system = "Du schreibst Release Notes für eine Bank in der Schweiz. Schreibe auf Deutsch (Schweiz) mit «ss» statt «ß», sachlich und kurz. " +
                     Goals[audience] + " Antworte nur mit dem Text, ohne Anrede und ohne Überschrift.";
        var user = $"Titel: {M(e.Title)}\nKategorie: {e.Category}\nBeschreibung: {M(e.Description)}\nTechnische Details: {M(e.TextTech)}\n" +
                   $"Betroffene Systeme: {M(e.Impact)}\nRisiko: {e.Risk}\nBisheriger Fachtext: {M(e.TextBusiness)}";
        var text = await Ask(system, user, key, ct);
        return text.Replace("ß", "ss").Trim();
    }

    /// <summary>Freie Anfrage für die angemeldete Person, mit ihrem eigenen Schlüssel (z. B. Hilfe beim Import).</summary>
    public Task<string> Complete(string system, string user, long userId, int maxTokens, CancellationToken ct) =>
        Ask(system, user, Ready(userId), ct, maxTokens);

    /// <summary>Kurze Probe, ob Einrichtung und eigener Schlüssel funktionieren.</summary>
    public Task<string> Test(long userId, CancellationToken ct) => Ask("Antworte nur mit dem Wort OK.", "Verbindungstest", Ready(userId), ct);

    /// <summary>Prüft Einrichtung und eigenen Schlüssel und gibt den Schlüssel zurück (leer bei «Lokal»).</summary>
    private string Ready(long userId)
    {
        if (db.IsDemo) throw new AssistantException(DemoOff);
        if (MissingSetup() is { } missing)
            throw new AssistantException($"Der Assistent ist nicht eingerichtet (es fehlt {missing}). Ein Administrator kann ihn unter Einstellungen › Assistent einrichten.");
        if (Local) return "";
        return KeyState(userId) switch
        {
            "ok" => Key(userId)!,
            "unlesbar" => throw new AssistantException("Ihr gespeicherter Schlüssel lässt sich auf diesem Server nicht mehr lesen. Bitte unter «Mein Konto» neu hinterlegen."),
            _ => throw new AssistantException("Für den Assistenten braucht es den Schlüssel Ihres Firmenkontos. Sie hinterlegen ihn unter «Mein Konto»."),
        };
    }

    private async Task<string> Ask(string system, string user, string key, CancellationToken ct, int maxTokens = 2000)
    {
        if (db.IsDemo) throw new AssistantException(DemoOff);
        try
        {
            return Provider == AssistantProviders.Claude ? await AskClaude(system, user, key, maxTokens, ct) : await AskOpenAICompatible(system, user, key, ct);
        }
        catch (AnthropicNotFoundException)
        {
            throw new AssistantException($"Claude kennt das Modell «{Model}» nicht (Antwort 404). Ein Administrator wählt unter Einstellungen › Assistent ein Modell aus der Liste oder trägt die genaue Kennung ein, z. B. claude-opus-5-5, nicht den Anzeigenamen.");
        }
        catch (AnthropicUnauthorizedException)
        {
            throw new AssistantException("Claude hat den Schlüssel abgelehnt (Antwort 401). Bitte unter «Mein Konto» den ganzen Schlüssel aus der Claude Console des Firmenkontos neu einfügen.");
        }
        catch (AnthropicException x)
        {
            // Die Meldung kann Teile der Anfrage enthalten, aber nie den Schlüssel: das SDK sendet ihn nur als Kopfzeile.
            throw new AssistantException("Claude hat die Anfrage abgelehnt oder ist nicht erreichbar: " + Short(x.Message));
        }
        catch (Exception x) when (x is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new AssistantException("Der Assistent ist nicht erreichbar: " + Short(x.Message));
        }
    }

    /// <summary>Für Tests: eine andere Adresse statt Anthropic oder OpenAI, aber nur auf diesem Rechner (127.0.0.1).
    /// So kann auch ein Eintrag in config.json die Schlüssel nicht an einen fremden Server lenken.</summary>
    private string? TestBase(string key) =>
        Uri.TryCreate(cfg[key], UriKind.Absolute, out var u) && u.IsLoopback ? cfg[key]!.TrimEnd('/') : null;

    private static string Short(string s) => s.Length > 300 ? s[..300] + " …" : s;

    /// <summary>Claude über das Firmenkonto bei Anthropic (Claude Console). Schlüssel gehören dort immer zu einer Organisation.</summary>
    private async Task<string> AskClaude(string system, string user, string key, int maxTokens, CancellationToken ct)
    {
        var client = new AnthropicClient
        {
            ApiKey = key,
            BaseUrl = TestBase("Assistant:ClaudeBaseUrl") ?? AssistantProviders.ClaudeUrl,
            HttpClient = http,
            MaxRetries = 2,
        };
        var msg = await client.Messages.Create(new MessageCreateParams
        {
            Model = Model,
            MaxTokens = maxTokens,
            System = system,
            OutputConfig = new OutputConfig { Effort = Effort.Low },
            Messages = [new UserMessageParam { Content = user }],
        }, ct);
        if (msg.StopReason == StopReason.Refusal) throw new AssistantException("Claude hat diesen Text nicht formuliert. Bitte selbst schreiben.");
        var text = string.Concat(msg.Content.Select(b => b.Value).OfType<TextBlock>().Select(t => t.Text));
        return text.Length > 0 ? text : throw new AssistantException("Claude hat keinen Text geliefert.");
    }

    /// <summary>Lokaler Server, Azure OpenAI (v1-Schnittstelle) und OpenAI sprechen dasselbe Format.</summary>
    private async Task<string> AskOpenAICompatible(string system, string user, string key, CancellationToken ct)
    {
        var body = new
        {
            model = Model, stream = false,
            messages = new[] { new { role = "system", content = system }, new { role = "user", content = user } },
        };
        var url = Provider == AssistantProviders.Azure ? Url + "/openai/v1/chat/completions"
            : Provider == AssistantProviders.OpenAI ? (TestBase("Assistant:OpenAIBaseUrl") ?? Url) + "/chat/completions"
            : Url + "/chat/completions";
        if (Local && await NetGuard.LocalAssistantProblem(url, ct) is { } outside) throw new AssistantException(outside);
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        switch (Provider)
        {
            case AssistantProviders.Azure:
                req.Headers.Add("api-key", key);
                break;
            case AssistantProviders.OpenAI:
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                // Bindet die Anfrage an die Organisation der Firma. Gehört der Schlüssel nicht dazu, lehnt OpenAI ab.
                req.Headers.Add("OpenAI-Organization", S("Assistant:OpenAIOrg"));
                break;
        }
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
            throw new AssistantException((int)res.StatusCode switch
            {
                401 or 403 => $"Der Anbieter hat die Anmeldung abgelehnt (Antwort {(int)res.StatusCode}). Bitte Schlüssel, Organisation oder Berechtigung prüfen.",
                404 => Provider == AssistantProviders.Azure
                    ? $"Azure kennt die Bereitstellung «{Model}» nicht (Antwort 404). Bitte unter Einstellungen › Assistent den Namen der Bereitstellung genau so eintragen, wie er im Azure-Portal steht."
                    : $"Der Anbieter kennt das Modell «{Model}» nicht (Antwort 404). Bitte unter Einstellungen › Assistent die genaue Kennung des Modells eintragen, nicht den Anzeigenamen.",
                _ => $"Der Assistent ist nicht erreichbar (Antwort {(int)res.StatusCode}).",
            });
        var json = await res.Content.ReadFromJsonAsync<JsonElement>(ct);
        return json.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
    }
}
