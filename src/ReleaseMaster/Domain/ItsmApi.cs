using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;

namespace ReleaseMaster.Domain;

/// <summary>Gemeinsame Teile der direkten Anbindungen: Prüfschritte und Fehlertexte bei nicht erreichbarem Server.</summary>
internal static class ItsmHttp
{
    public static HeatCheck Ok(string id, string title, string detail) => new(id, "ok", title, detail);
    public static HeatCheck Bad(string id, string title, string detail) => new(id, "bad", title, detail);
    public static HeatCheck Skip(string id, string title) => new(id, "skip", title, "Wird nicht geprüft, solange der Schritt davor fehlschlägt.");

    public static HeatResult Unreachable(Exception x, string tool) => new(false, [Bad("addr", "Adresse nicht erreichbar",
        x is TaskCanceledException ? "Keine Antwort innerhalb der Wartezeit."
        : x.InnerException is AuthenticationException || x is AuthenticationException
            ? "Das HTTPS-Zertifikat des Servers wird nicht vertraut. Bei einem eigenen Server das Stammzertifikat der Firma auf dem Release-Master-Server installieren."
            : $"Der Server antwortet nicht. Adresse prüfen und ob der Release-Master-Server {tool} über HTTPS (Port 443) erreichen darf."),
        Skip("key", "Anmeldung"), Skip("perm", "Rechte")], 0);

    public static bool IsNetError(Exception x) => x is HttpRequestException or TaskCanceledException or AuthenticationException;

    public static string Str(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var p)) return "";
        return p.ValueKind switch
        {
            JsonValueKind.String => p.GetString() ?? "",
            JsonValueKind.Number => p.GetRawText(),
            // ServiceNow mit sysparm_display_value=all: {"display_value": "...", "value": "..."}
            JsonValueKind.Object when p.TryGetProperty("display_value", out var d) && d.ValueKind == JsonValueKind.String => d.GetString() ?? "",
            // Jira: status = {"name": "..."}
            JsonValueKind.Object when p.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String => n.GetString() ?? "",
            _ => "",
        };
    }
}

/// <summary>
/// Liest Change-Requests aus ServiceNow über die Table-API (<c>/api/now/table/change_request</c>), nur lesend.
/// Anmeldung mit API-Schlüssel (Kopfzeile <c>x-sn-apikey</c>, ab Release Washington DC) oder mit einem technischen
/// Benutzer (Basic). Nummern: ServiceNow «CHG0030001» ist in Release Master der Change 30001.
/// </summary>
public sealed class ServiceNowClient(HttpClient http)
{
    public const string Fields = "number,state,short_description";
    private static readonly ItsmTool Tool = ItsmTools.Get(ItsmTools.ServiceNow);

    /// <summary>ServiceNow-Nummer zu einer Release-Master-Nummer: «CHG» und mindestens sieben Stellen.</summary>
    public static string Key(string number) => "CHG" + number.PadLeft(7, '0');

    /// <summary>Alle Schreibweisen, unter denen ServiceNow die Nummer führen kann: Instanzen nummerieren mit sieben oder mehr
    /// Stellen (z. B. «CHG00030001»). Die Antwort wird wieder normalisiert, darum schaden zusätzliche Varianten nicht.</summary>
    public static IEnumerable<string> Keys(string number) => Enumerable.Range(7, 4).Select(w => "CHG" + number.PadLeft(w, '0')).Distinct();

    private static HttpRequestMessage Get(HeatSettings s, string secret, string query)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, $"https://{s.Host}/api/now/table/change_request?{query}");
        if (s.Auth == HeatSettings.AuthBasic)
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(s.User + ":" + secret)));
        else req.Headers.TryAddWithoutValidation("x-sn-apikey", secret);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        return req;
    }

    /// <summary>Prüft Adresse, Anmeldung und Leserecht mit einer einzigen Abfrage. Schreibt nichts.</summary>
    public async Task<HeatResult> Test(HeatSettings s, string secret, CancellationToken ct)
    {
        HttpResponseMessage res;
        try { res = await http.SendAsync(Get(s, secret, "sysparm_limit=1&sysparm_display_value=true&sysparm_exclude_reference_link=true&sysparm_fields=" + Fields), ct); }
        catch (Exception x) when (ItsmHttp.IsNetError(x)) { return ItsmHttp.Unreachable(x, "ServiceNow"); }
        using (res)
        {
            var addr = ItsmHttp.Ok("addr", "Adresse erreichbar", "Der Server antwortet über HTTPS, das Zertifikat ist gültig.");
            switch (res.StatusCode)
            {
                case HttpStatusCode.Unauthorized:
                    return new HeatResult(false, [addr, ItsmHttp.Bad("key", "Anmeldung abgelehnt", s.Auth == HeatSettings.AuthBasic
                        ? "ServiceNow kennt diesen Benutzer oder dieses Passwort nicht, oder der Benutzer ist gesperrt. Beim technischen Benutzer «Web service access only» setzen und das Passwort prüfen."
                        : "ServiceNow kennt diesen API-Schlüssel nicht, er ist abgelaufen, oder die Authentifizierungsrichtlinie (REST API Key) erlaubt die Table-API nicht. Der ServiceNow-Admin soll Schlüssel und Richtlinie prüfen."),
                        ItsmHttp.Skip("perm", "Rechte")], 0);
                case HttpStatusCode.Forbidden:
                    return new HeatResult(false, [addr, ItsmHttp.Ok("key", "Anmeldung gültig", "ServiceNow hat die Anmeldung angenommen."), ItsmHttp.Bad("perm", "Recht fehlt",
                        "Der Benutzer darf change_request nicht lesen. Der ServiceNow-Admin soll ihm eine Rolle mit Leserecht geben (z. B. «itil» oder eine eigene Leserolle).")], 0);
                case HttpStatusCode.NotFound:
                    return new HeatResult(false, [ItsmHttp.Bad("addr", "Table-API nicht gefunden",
                        "Unter dieser Adresse gibt es keine ServiceNow-Table-API für change_request. Adresse prüfen (z. B. firma.service-now.com) und ob Change Management aktiv ist."),
                        ItsmHttp.Skip("key", "Anmeldung"), ItsmHttp.Skip("perm", "Rechte")], 0);
            }
            if (!res.IsSuccessStatusCode)
                return new HeatResult(false, [ItsmHttp.Bad("addr", "Unerwartete Antwort", $"ServiceNow antwortet mit {(int)res.StatusCode} {res.ReasonPhrase}."), ItsmHttp.Skip("key", "Anmeldung"), ItsmHttp.Skip("perm", "Rechte")], 0);
            try
            {
                var list = Parse(await res.Content.ReadAsStringAsync(ct));
                return new HeatResult(true, [addr, ItsmHttp.Ok("key", "Anmeldung gültig", "ServiceNow hat die Anmeldung angenommen."),
                    ItsmHttp.Ok("perm", "Rechte reichen", "Change-Requests sind lesbar. Release Master schreibt nie etwas nach ServiceNow.")], list.Count);
            }
            catch (JsonException)
            {
                return new HeatResult(false, [ItsmHttp.Bad("addr", "Keine ServiceNow-Antwort", "Die Antwort ist kein JSON. Steht vor ServiceNow eine Anmeldeseite (SSO) oder ein Proxy?"), ItsmHttp.Skip("key", "Anmeldung"), ItsmHttp.Skip("perm", "Rechte")], 0);
            }
        }
    }

    /// <summary>Liest die genannten Changes, 20 je Abfrage. Wirft <see cref="HeatException"/> bei einem Fehler.</summary>
    public async Task<List<HeatChange>> Fetch(HeatSettings s, string secret, IReadOnlyCollection<string> numbers, CancellationToken ct)
    {
        var all = new List<HeatChange>();
        foreach (var chunk in numbers.Where(n => n.Length is > 0 and <= 20 && n.All(char.IsAsciiDigit)).Chunk(20))
        {
            var query = "numberIN" + string.Join(",", chunk.SelectMany(Keys));
            HttpResponseMessage res;
            try { res = await http.SendAsync(Get(s, secret, "sysparm_display_value=true&sysparm_exclude_reference_link=true&sysparm_fields=" + Fields
                + "&sysparm_limit=" + chunk.Length * 4 + "&sysparm_query=" + Uri.EscapeDataString(query)), ct); }
            catch (Exception x) when (ItsmHttp.IsNetError(x)) { throw new HeatException("ServiceNow ist nicht erreichbar: " + x.Message); }
            using (res)
            {
                if (!res.IsSuccessStatusCode) throw new HeatException($"ServiceNow antwortet mit {(int)res.StatusCode} {res.ReasonPhrase}. Verbindungstest unter Einstellungen › Ticket-System ausführen.");
                try { all.AddRange(Parse(await res.Content.ReadAsStringAsync(ct))); }
                catch (JsonException) { throw new HeatException("Die Antwort von ServiceNow ist kein gültiges JSON."); }
            }
        }
        return all;
    }

    /// <summary>Liest <c>{"result":[{"number":"CHG0030001","state":"Scheduled","short_description":"…"}]}</c>.</summary>
    public static List<HeatChange> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Array) throw new JsonException("result fehlt");
        var list = new List<HeatChange>();
        foreach (var item in result.EnumerateArray())
            if (Tool.Normalize(ItsmHttp.Str(item, "number")) is { } n)
                list.Add(new HeatChange(n, ItsmHttp.Str(item, "state"), ItsmHttp.Str(item, "short_description")));
        return list;
    }
}

/// <summary>
/// Liest Changes aus Jira Service Management über die Suche mit JQL, nur lesend. Jira Cloud: <c>/rest/api/3/search/jql</c>
/// mit E-Mail und API-Token (Basic). Jira Data Center: <c>/rest/api/2/search</c> mit persönlichem Zugriffstoken (Bearer).
/// Nummern: «ITSM-12» ist in Release Master der Change 12 im eingestellten Projekt.
/// </summary>
public sealed class JiraClient(HttpClient http)
{
    public const string Fields = "summary,status,issuetype";

    public static string Key(HeatSettings s, string number) => s.Project + "-" + number;

    private static HttpRequestMessage Get(HeatSettings s, string secret, string jql, int max)
    {
        var path = s.Variant == HeatSettings.Server ? "/rest/api/2/search" : "/rest/api/3/search/jql";
        var req = new HttpRequestMessage(HttpMethod.Get, $"https://{s.Host}{path}?jql={Uri.EscapeDataString(jql)}&fields={Fields}&maxResults={max}");
        req.Headers.Authorization = s.Variant == HeatSettings.Server
            ? new AuthenticationHeaderValue("Bearer", secret)
            : new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(s.User + ":" + secret)));
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        return req;
    }

    private static string Quote(string project) => "\"" + project.Replace("\"", "", StringComparison.Ordinal) + "\"";

    /// <summary>Prüft Adresse, Anmeldung und Leserecht im Projekt mit einer einzigen Suche. Schreibt nichts.</summary>
    public async Task<HeatResult> Test(HeatSettings s, string secret, CancellationToken ct)
    {
        HttpResponseMessage res;
        try { res = await http.SendAsync(Get(s, secret, "project = " + Quote(s.Project) + " ORDER BY created DESC", 1), ct); }
        catch (Exception x) when (ItsmHttp.IsNetError(x)) { return ItsmHttp.Unreachable(x, "Jira"); }
        using (res)
        {
            var addr = ItsmHttp.Ok("addr", "Adresse erreichbar", "Der Server antwortet über HTTPS, das Zertifikat ist gültig.");
            switch (res.StatusCode)
            {
                case HttpStatusCode.Unauthorized:
                    return new HeatResult(false, [addr, ItsmHttp.Bad("key", "Anmeldung abgelehnt", s.Variant == HeatSettings.Server
                        ? "Jira kennt dieses Token nicht oder es ist abgelaufen. Ein neues persönliches Zugriffstoken für das Lese-Konto erstellen."
                        : "Jira kennt diese Kombination aus E-Mail und API-Token nicht, oder das Token ist abgelaufen. Ein neues API-Token für das Lese-Konto erstellen (id.atlassian.com › Sicherheit › API-Token)."),
                        ItsmHttp.Skip("perm", "Rechte")], 0);
                case HttpStatusCode.Forbidden:
                    return new HeatResult(false, [addr, ItsmHttp.Bad("key", "Anmeldung gesperrt", "Jira verweigert die Anmeldung (z. B. CAPTCHA nach Fehlversuchen oder API-Zugriff gesperrt). Einmal im Browser mit dem Lese-Konto anmelden, dann erneut testen."),
                        ItsmHttp.Skip("perm", "Rechte")], 0);
                case HttpStatusCode.BadRequest:
                    return new HeatResult(false, [addr, ItsmHttp.Ok("key", "Anmeldung gültig", "Jira hat die Anmeldung angenommen."), ItsmHttp.Bad("perm", "Projekt nicht lesbar",
                        $"Das Projekt «{s.Project}» gibt es nicht, oder das Lese-Konto darf es nicht sehen. Projektschlüssel prüfen und dem Konto das Recht «Projekte durchsuchen» geben.")], 0);
                case HttpStatusCode.NotFound:
                    return new HeatResult(false, [ItsmHttp.Bad("addr", "Such-Schnittstelle nicht gefunden",
                        s.Variant == HeatSettings.Server
                            ? "Unter dieser Adresse gibt es keine Jira-REST-Schnittstelle. Adresse prüfen; läuft Jira unter einem Pfad (z. B. /jira), wird das nicht unterstützt."
                            : "Unter dieser Adresse gibt es keine Jira-Cloud-Suche. Adresse prüfen (z. B. firma.atlassian.net)."),
                        ItsmHttp.Skip("key", "Anmeldung"), ItsmHttp.Skip("perm", "Rechte")], 0);
            }
            if (!res.IsSuccessStatusCode)
                return new HeatResult(false, [ItsmHttp.Bad("addr", "Unerwartete Antwort", $"Jira antwortet mit {(int)res.StatusCode} {res.ReasonPhrase}."), ItsmHttp.Skip("key", "Anmeldung"), ItsmHttp.Skip("perm", "Rechte")], 0);
            try
            {
                var list = Parse(await res.Content.ReadAsStringAsync(ct), s.Project);
                return new HeatResult(true, [addr, ItsmHttp.Ok("key", "Anmeldung gültig", "Jira hat die Anmeldung angenommen."),
                    ItsmHttp.Ok("perm", "Rechte reichen", $"Vorgänge im Projekt «{s.Project}» sind lesbar. Release Master schreibt nie etwas nach Jira.")], list.Count);
            }
            catch (JsonException)
            {
                return new HeatResult(false, [ItsmHttp.Bad("addr", "Keine Jira-Antwort", "Die Antwort ist kein JSON. Steht vor Jira eine Anmeldeseite (SSO) oder ein Proxy?"), ItsmHttp.Skip("key", "Anmeldung"), ItsmHttp.Skip("perm", "Rechte")], 0);
            }
        }
    }

    /// <summary>Liest die genannten Changes, 20 je Abfrage. Kennt Jira einen Schlüssel nicht, lehnt es die ganze Suche ab
    /// (400); dann wird jeder Schlüssel des Blocks einzeln gelesen und die unbekannten fehlen im Ergebnis.</summary>
    public async Task<List<HeatChange>> Fetch(HeatSettings s, string secret, IReadOnlyCollection<string> numbers, CancellationToken ct)
    {
        var all = new List<HeatChange>();
        bool asked = false, answered = false;
        foreach (var chunk in numbers.Where(n => n.Length is > 0 and <= 20 && n.All(char.IsAsciiDigit)).Chunk(20))
        {
            asked = true;
            var (ok, list) = await Search(s, secret, chunk, ct);
            if (ok) { answered = true; all.AddRange(list); continue; }
            foreach (var one in chunk)
                if (await Search(s, secret, [one], ct) is (true, var single)) { answered = true; all.AddRange(single); }
        }
        // Lehnt Jira jede Abfrage ab, liegt es kaum an den Schlüsseln: Ist das Projekt selbst unbekannt oder für das
        // Lese-Konto unsichtbar, gälte der Abgleich sonst als gelungen («0 gelesen»), und das Gate merkte es erst nach einem Tag.
        if (asked && !answered)
        {
            HttpResponseMessage probe;
            try { probe = await http.SendAsync(Get(s, secret, "project = " + Quote(s.Project), 1), ct); }
            catch (Exception x) when (ItsmHttp.IsNetError(x)) { throw new HeatException("Jira ist nicht erreichbar: " + x.Message); }
            using (probe)
                if (probe.StatusCode == HttpStatusCode.BadRequest)
                    throw new HeatException($"Jira lehnt Abfragen für das Projekt «{s.Project}» ab (400). Gibt es das Projekt noch, und darf das Lese-Konto es sehen?");
        }
        return all;
    }

    private async Task<(bool Ok, List<HeatChange> List)> Search(HeatSettings s, string secret, string[] numbers, CancellationToken ct)
    {
        var jql = "project = " + Quote(s.Project) + " AND issuekey in (" + string.Join(", ", numbers.Select(n => Key(s, n))) + ")";
        HttpResponseMessage res;
        try { res = await http.SendAsync(Get(s, secret, jql, numbers.Length), ct); }
        catch (Exception x) when (ItsmHttp.IsNetError(x)) { throw new HeatException("Jira ist nicht erreichbar: " + x.Message); }
        using (res)
        {
            if (res.StatusCode == HttpStatusCode.BadRequest) return (false, []);
            if (!res.IsSuccessStatusCode) throw new HeatException($"Jira antwortet mit {(int)res.StatusCode} {res.ReasonPhrase}. Verbindungstest unter Einstellungen › Ticket-System ausführen.");
            try { return (true, Parse(await res.Content.ReadAsStringAsync(ct), s.Project)); }
            catch (JsonException) { throw new HeatException("Die Antwort von Jira ist kein gültiges JSON."); }
        }
    }

    /// <summary>Liest <c>{"issues":[{"key":"ITSM-12","fields":{"summary":"…","status":{"name":"…"}}}]}</c>. Nur Vorgänge
    /// des eingestellten Projekts.</summary>
    public static List<HeatChange> Parse(string json, string project)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("issues", out var issues) || issues.ValueKind != JsonValueKind.Array) throw new JsonException("issues fehlt");
        var list = new List<HeatChange>();
        foreach (var item in issues.EnumerateArray())
        {
            var key = ItsmHttp.Str(item, "key");
            if (!key.StartsWith(project + "-", StringComparison.OrdinalIgnoreCase)) continue;
            var n = key[(project.Length + 1)..].TrimStart('0');
            if (n.Length is 0 or > 20 || !n.All(char.IsAsciiDigit)) continue;
            var f = item.TryGetProperty("fields", out var ff) ? ff : default;
            list.Add(new HeatChange(n, ItsmHttp.Str(f, "status"), ItsmHttp.Str(f, "summary")));
        }
        return list;
    }
}
