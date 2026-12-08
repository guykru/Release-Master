using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Api;

namespace ReleaseMaster.Domain;

public sealed class AssistantException(string message) : Exception(message);

/// <summary>
/// Formuliert Texte je Zielgruppe mit einem Sprachmodell im Netz des Kunden (OpenAI-kompatible Schnittstelle,
/// z. B. Ollama, LM Studio oder vLLM). Ohne Adresse ist der Assistent aus. Es werden keine Daten gespeichert.
/// </summary>
public sealed class Assistant(Db db, IConfiguration cfg, HttpClient http)
{
    public string Url => AdminApi.Setting(db, cfg, "Assistant:Url").TrimEnd('/');
    public bool Configured => Url.Length > 0;

    private static readonly Dictionary<string, string> Goals = new()
    {
        ["fach"] = "Zielgruppe: Fachbereich der Bank. Erkläre ohne IT-Fachbegriffe, was sich für Mitarbeitende und Kunden ändert und ob sie etwas tun müssen. Höchstens drei Sätze.",
        ["mgmt"] = "Zielgruppe: Management. Nenne in ein bis zwei Sätzen Nutzen, Risiko und ob Kunden betroffen sind.",
    };

    public async Task<string> Suggest(Entry e, string audience, CancellationToken ct)
    {
        if (!Configured) throw new AssistantException("Der Assistent ist nicht eingerichtet. Ein Administrator kann ihn unter Einstellungen › Assistent einrichten.");
        var system = "Du schreibst Release Notes für eine Bank in der Schweiz. Schreibe auf Deutsch (Schweiz) mit «ss» statt «ß», sachlich und kurz. " +
                     Goals[audience] + " Antworte nur mit dem Text, ohne Anrede und ohne Überschrift.";
        var user = $"Titel: {e.Title}\nKategorie: {e.Category}\nBeschreibung: {e.Description}\nTechnische Details: {e.TextTech}\n" +
                   $"Betroffene Systeme: {e.Impact}\nRisiko: {e.Risk}\nBisheriger Fachtext: {e.TextBusiness}";
        var body = new
        {
            model = AdminApi.Setting(db, cfg, "Assistant:Model"), temperature = 0.2, stream = false,
            messages = new[] { new { role = "system", content = system }, new { role = "user", content = user } },
        };
        try
        {
            using var res = await http.PostAsJsonAsync(Url + "/chat/completions", body, ct);
            if (!res.IsSuccessStatusCode) throw new AssistantException($"Der Assistent ist nicht erreichbar (Antwort {(int)res.StatusCode}).");
            var json = await res.Content.ReadFromJsonAsync<JsonElement>(ct);
            var text = json.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
            return text.Replace("ß", "ss").Trim();
        }
        catch (Exception x) when (x is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new AssistantException("Der Assistent ist nicht erreichbar: " + x.Message);
        }
    }
}
