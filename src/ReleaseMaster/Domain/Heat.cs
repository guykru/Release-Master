using System.Globalization;
using System.Net;
using System.Security.Authentication;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;

namespace ReleaseMaster.Domain;

/// <summary>
/// Einstellungen der direkten Anbindung an das Ticket-System (Ivanti/Heat, ServiceNow oder Jira Service Management). Der
/// Schlüssel (API-Schlüssel, Token oder Passwort) ist hier im Klartext, gespeichert wird er mit Data Protection geschützt
/// und nie an den Browser zurückgegeben. Er gehört zum Tool und zur Adresse, mit denen er gespeichert wurde
/// (<see cref="ApiTool"/>, <see cref="Host"/>), und geht nie an ein anderes Tool oder eine andere Adresse.
/// </summary>
public sealed record HeatSettings(string Variant, string Host, string? ApiKey, bool KeyUnreadable, int IntervalMinutes, string[] ApprovedStatuses)
{
    public const string Cloud = "Cloud", Server = "Server";
    /// <summary>Anmeldeart bei ServiceNow: API-Schlüssel (Kopfzeile x-sn-apikey) oder technischer Benutzer mit Passwort.</summary>
    public const string AuthApiKey = "apikey", AuthBasic = "basic";
    public const string Purpose = "ReleaseMaster.Heat.ApiKey";
    public const string KeyVariant = "Heat:Variant", KeyHost = "Heat:Url", KeyApiKey = "Heat:ApiKey",
        KeyInterval = "Heat:IntervalMinutes", KeyApproved = "Heat:ApprovedStatuses",
        KeyApiTool = "Heat:ApiTool", KeyUser = "Heat:User", KeyAuth = "Heat:Auth", KeyProject = "Heat:Project";
    public const string DefaultApproved = "Approved, Scheduled, Implemented";

    /// <summary>Gewähltes Tool (Einstellungen › Ticket-System). Ohne Wahl: Ivanti.</summary>
    public string Tool { get; init; } = ItsmTools.Ivanti;
    /// <summary>Tool, für das Adresse und Schlüssel gespeichert wurden. Alte Installationen: Ivanti.</summary>
    public string ApiTool { get; init; } = ItsmTools.Ivanti;
    /// <summary>ServiceNow: technischer Benutzer bei Anmeldeart «basic». Jira Cloud: E-Mail des Kontos zum API-Token.</summary>
    public string User { get; init; } = "";
    /// <summary>ServiceNow: «apikey» oder «basic».</summary>
    public string Auth { get; init; } = AuthApiKey;
    /// <summary>Jira: Projektschlüssel, z. B. «ITSM». Daraus wird «ITSM-12» für die Nummer 12.</summary>
    public string Project { get; init; } = "";

    /// <summary>Direkte Anbindung eingerichtet und für das gewählte Tool gespeichert.</summary>
    public bool Configured => Host.Length > 0 && ApiKey is not null && ApiTool == Tool && ItsmTools.Get(Tool).Api.Length > 0
        && (Tool != ItsmTools.Jira || Project.Length > 0);

    public static HeatSettings Load(Db db, IDataProtectionProvider dp)
    {
        var v = db.Query("SELECT key, value FROM settings WHERE key LIKE 'Heat:%' OR key=$a", r => (r.GetString(0), r.GetString(1)), ItsmTools.KeyTool)
            .ToDictionary(x => x.Item1, x => x.Item2);
        string? key = null;
        var stored = v.GetValueOrDefault(KeyApiKey) ?? "";
        if (stored.Length > 0)
        {
            try { key = dp.CreateProtector(Purpose).Unprotect(stored); }
            catch (System.Security.Cryptography.CryptographicException) { key = null; }
        }
        var tool = ItsmTools.Get(v.GetValueOrDefault(ItsmTools.KeyTool)).Id;
        return new HeatSettings(
            v.GetValueOrDefault(KeyVariant) == Server ? Server : Cloud,
            v.GetValueOrDefault(KeyHost) ?? "",
            key, key is null && stored.Length > 0,
            int.TryParse(v.GetValueOrDefault(KeyInterval), out var m) && m is >= 5 and <= 1440 ? m : 15,
            ParseStatuses(v.GetValueOrDefault(KeyApproved) ?? ItsmTools.Get(tool).DefaultApproved))
        {
            Tool = tool,
            ApiTool = ItsmTools.Exists(v.GetValueOrDefault(KeyApiTool)) ? v[KeyApiTool] : ItsmTools.Ivanti,
            User = v.GetValueOrDefault(KeyUser) ?? "",
            Auth = v.GetValueOrDefault(KeyAuth) == AuthBasic ? AuthBasic : AuthApiKey,
            Project = v.GetValueOrDefault(KeyProject) ?? "",
        };
    }

    public const string KeyAgain = "Die Adresse ist neu. Bitte den Schlüssel noch einmal eingeben: der gespeicherte Schlüssel wird nur an die bisherige Adresse gesendet.";
    public const string KeyAgainTool = "Das Tool ist neu. Bitte den Schlüssel noch einmal eingeben: der gespeicherte Schlüssel gehört zum bisherigen Tool.";

    public static string[] ParseStatuses(string s) =>
        s.Split((char[])[',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>Prüft die Adresse: nur der Host (optional mit Port), ohne https:// und ohne Pfad. Gibt die Fehlermeldung zurück oder null.</summary>
    public static string? HostProblem(string variant, string host) => HostProblem(ItsmTools.Ivanti, variant, host);

    public static string? HostProblem(string tool, string variant, string host)
    {
        if (host.Length == 0) return null;
        if (host.Contains("://", StringComparison.Ordinal)) return "Bitte nur den Servernamen eingeben, ohne https://.";
        if (host.IndexOfAny(['/', '?', '#', ' ', '@', '\\']) >= 0) return "Bitte nur den Servernamen eingeben, ohne Pfad.";
        if (host.Length > 253 || Uri.CheckHostName(host.Split(':')[0]) == UriHostNameType.Unknown
            || (host.Contains(':') && !(host.Split(':') is [_, var p] && int.TryParse(p, out var port) && port is > 0 and < 65536)))
            return "Das ist kein gültiger Servername.";
        var name = host.Split(':')[0];
        if (tool == ItsmTools.Ivanti && variant == Cloud && !name.EndsWith(".ivanticloud.com", StringComparison.OrdinalIgnoreCase))
            return "Eine Ivanti-Cloud-Adresse endet auf .ivanticloud.com, z. B. firma.ivanticloud.com.";
        if (tool == ItsmTools.Jira && variant == Cloud && !name.EndsWith(".atlassian.net", StringComparison.OrdinalIgnoreCase))
            return "Eine Jira-Cloud-Adresse endet auf .atlassian.net, z. B. firma.atlassian.net.";
        return null;
    }

    /// <summary>Jira-Projektschlüssel: Grossbuchstabe, dann Grossbuchstaben, Ziffern oder _, höchstens 20 Zeichen.</summary>
    public static bool ValidProject(string p) => Regex.IsMatch(p, @"^[A-Z][A-Z0-9_]{0,19}$");

    /// <summary>Change-Nummern aus dem Feld «Ticket», z. B. «CHG 4711» oder «4711, 4712». Ohne Kürzel nur Zahlen ab drei
    /// Stellen; mit «CHG» davor auch kürzere (z. B. «CHG 12» aus Jira oder Freshservice). Nummern mit «INC» oder «PRB»
    /// davor sind Incidents und Problems und zählen hier nicht.</summary>
    public static string[] Numbers(string reference) =>
        Regex.Matches(reference ?? "", @"(?<![A-Z0-9])CHG[\s\-#:]*(\d{1,20})|(?<!(?:INC|PRB|PROBLEM|CHG)[\s\-#:]*\d*)(?<!\d)(\d{3,20})", RegexOptions.IgnoreCase)
            .Select(m => (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).TrimStart('0')).Where(n => n.Length > 0).Distinct().ToArray();

    /// <summary>Incident-Nummern aus dem Feld «Ticket»: Zahlen mit «INC» davor, z. B. «INC 12345» oder «INC 7».</summary>
    public static string[] IncidentNumbers(string reference) =>
        Regex.Matches(reference ?? "", @"(?<![A-Z0-9])INC[\s\-#:]*(\d{1,20})", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value.TrimStart('0')).Where(n => n.Length > 0).Distinct().ToArray();

    /// <summary>Problem-Nummern aus dem Feld «Ticket»: Zahlen mit «PRB» (oder «Problem») davor, z. B. «PRB 2031».</summary>
    public static string[] ProblemNumbers(string reference) =>
        Regex.Matches(reference ?? "", @"(?<![A-Z0-9])(?:PRB|PROBLEM)[\s\-#:]*(\d{1,20})", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value.TrimStart('0')).Where(n => n.Length > 0).Distinct().ToArray();
}

/// <summary>Ein Schritt des Verbindungstests.</summary>
public sealed record HeatCheck(string Id, string State, string Title, string Detail);

/// <summary>Ergebnis eines Tests oder Abgleichs.</summary>
public sealed record HeatResult(bool Ok, HeatCheck[] Checks, int Count);

/// <summary>Ein Change aus Heat, wie Release Master ihn speichert. <c>Extra</c> sind die übrigen Spalten eines Exports
/// (Spalte → Wert); <c>null</c> heisst «nicht geliefert», dann bleiben die gespeicherten Werte (z. B. beim Abgleich über die API).</summary>
public sealed record HeatChange(string Number, string Status, string Subject, IReadOnlyDictionary<string, string>? Extra = null);

/// <summary>
/// Liest Changes aus Ivanti Service Manager über die REST-Schnittstelle (OData), nur lesend.
/// Anmeldung mit API-Schlüssel: <c>Authorization: rest_api_key=…</c>. Den Schlüssel gibt es in Ivanti ab 2017.3,
/// in der Cloud immer. Ältere Server haben keine REST-Schnittstelle; dort bleibt der Export als Weg.
/// </summary>
public sealed class HeatClient(HttpClient http)
{
    public const string Fields = "ChangeNumber,Status,Subject";

    private static HttpRequestMessage Get(string host, string key, string query)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, $"https://{host}/api/odata/businessobject/changes?{query}");
        req.Headers.TryAddWithoutValidation("Authorization", "rest_api_key=" + key);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        return req;
    }

    private static HeatCheck Ok(string id, string title, string detail) => new(id, "ok", title, detail);
    private static HeatCheck Bad(string id, string title, string detail) => new(id, "bad", title, detail);
    private static HeatCheck Skip(string id, string title) => new(id, "skip", title, "Wird nicht geprüft, solange der Schritt davor fehlschlägt.");

    /// <summary>Prüft Adresse, Schlüssel und Leserecht mit einer einzigen Abfrage. Schreibt nichts.</summary>
    public async Task<HeatResult> Test(string host, string key, CancellationToken ct)
    {
        HttpResponseMessage res;
        try { res = await http.SendAsync(Get(host, key, "$top=1&$select=" + Fields), ct); }
        catch (Exception x) when (x is HttpRequestException or TaskCanceledException or AuthenticationException)
        {
            var why = x is TaskCanceledException ? "Keine Antwort innerhalb der Wartezeit."
                : x.InnerException is AuthenticationException || x is AuthenticationException
                    ? "Das HTTPS-Zertifikat des Servers wird nicht vertraut. Bei einem eigenen Server das Stammzertifikat der Firma auf dem Release-Master-Server installieren."
                    : "Der Server antwortet nicht. Adresse prüfen und ob der Release-Master-Server Ivanti über HTTPS (Port 443) erreichen darf.";
            return new HeatResult(false, [Bad("addr", "Adresse nicht erreichbar", why), Skip("key", "Schlüssel"), Skip("perm", "Rechte")], 0);
        }
        using (res)
        {
            var addr = Ok("addr", "Adresse erreichbar", "Der Server antwortet über HTTPS, das Zertifikat ist gültig.");
            switch (res.StatusCode)
            {
                case HttpStatusCode.Unauthorized:
                    return new HeatResult(false, [addr, Bad("key", "Schlüssel abgelehnt",
                        "Ivanti kennt diesen Schlüssel nicht, er ist abgelaufen oder auf eine andere IP-Adresse beschränkt. Der Ivanti-Admin soll Schlüssel, Schlüsselgruppe und IP-Beschränkung prüfen."),
                        Skip("perm", "Rechte")], 0);
                case HttpStatusCode.Forbidden:
                    return new HeatResult(false, [addr, Ok("key", "Schlüssel gültig", "Ivanti hat den Schlüssel angenommen."), Bad("perm", "Recht fehlt",
                        "Die Rolle des Schlüssels darf Change-Requests nicht lesen. Der Ivanti-Admin soll der Rolle das Leserecht auf «Change» geben.")], 0);
                case HttpStatusCode.NotFound:
                    return new HeatResult(false, [Bad("addr", "REST-Schnittstelle nicht gefunden",
                        "Unter dieser Adresse gibt es keine Ivanti-REST-Schnittstelle. Adresse prüfen. Ältere Heat-Versionen (vor 2017.3) haben keine: Dann den Export unter «Ohne Zugang» nutzen."),
                        Skip("key", "Schlüssel"), Skip("perm", "Rechte")], 0);
            }
            if (!res.IsSuccessStatusCode)
                return new HeatResult(false, [Bad("addr", "Unerwartete Antwort", $"Ivanti antwortet mit {(int)res.StatusCode} {res.ReasonPhrase}."), Skip("key", "Schlüssel"), Skip("perm", "Rechte")], 0);
            try
            {
                var list = Parse(await res.Content.ReadAsStringAsync(ct));
                return new HeatResult(true, [addr, Ok("key", "Schlüssel gültig", "Ivanti hat den Schlüssel angenommen."),
                    Ok("perm", "Rechte reichen", "Change-Requests sind lesbar. Release Master schreibt nie etwas nach Ivanti.")], list.Count);
            }
            catch (JsonException)
            {
                return new HeatResult(false, [Bad("addr", "Keine Ivanti-Antwort", "Die Antwort ist kein JSON. Steht vor Ivanti eine Anmeldeseite oder ein Proxy?"), Skip("key", "Schlüssel"), Skip("perm", "Rechte")], 0);
            }
        }
    }

    /// <summary>Liest die genannten Changes, 20 je Abfrage. Wirft <see cref="HeatException"/> bei einem Fehler.</summary>
    public async Task<List<HeatChange>> Fetch(string host, string key, IReadOnlyCollection<string> numbers, CancellationToken ct)
    {
        var all = new List<HeatChange>();
        foreach (var chunk in numbers.Where(n => n.All(char.IsAsciiDigit)).Chunk(20))
        {
            var filter = string.Join(" or ", chunk.Select(n => "ChangeNumber eq " + n));
            HttpResponseMessage res;
            try { res = await http.SendAsync(Get(host, key, "$select=" + Fields + "&$top=" + chunk.Length + "&$filter=" + Uri.EscapeDataString(filter)), ct); }
            catch (Exception x) when (x is HttpRequestException or TaskCanceledException or AuthenticationException) { throw new HeatException("Ivanti ist nicht erreichbar: " + x.Message); }
            using (res)
            {
                if (!res.IsSuccessStatusCode) throw new HeatException($"Ivanti antwortet mit {(int)res.StatusCode} {res.ReasonPhrase}. Verbindungstest unter Einstellungen › Ticket-System ausführen.");
                try { all.AddRange(Parse(await res.Content.ReadAsStringAsync(ct))); }
                catch (JsonException) { throw new HeatException("Die Antwort von Ivanti ist kein gültiges JSON."); }
            }
        }
        return all;
    }

    /// <summary>Liest die OData-Antwort <c>{"value":[{"ChangeNumber":4711,"Status":"Approved","Subject":"…"}]}</c>.</summary>
    public static List<HeatChange> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array) throw new JsonException("value fehlt");
        var list = new List<HeatChange>();
        foreach (var item in value.EnumerateArray())
        {
            string S(string name) => item.TryGetProperty(name, out var p)
                ? p.ValueKind == JsonValueKind.Number ? p.GetRawText() : p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "" : "";
            var number = S("ChangeNumber").Split('.')[0].TrimStart('0');
            if (number.Length > 0) list.Add(new HeatChange(number, S("Status"), S("Subject")));
        }
        return list;
    }
}

public sealed class HeatException(string message) : Exception(message);

/// <summary>Gespeicherte Heat-Changes und ihr Stand. Grundlage für das Gate «Heat-Changes vom CAB genehmigt».</summary>
public sealed record HeatState(bool Active, IReadOnlyDictionary<string, string> Status, string[] Approved, DateTime? DataAt, string Source)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);

    private static Dictionary<string, string> Settings(Db db) =>
        db.Query("SELECT key, value FROM settings WHERE key IN ('Heat:Url','Heat:ApiKey','Heat:ApprovedStatuses','Heat:ApiTool','Itsm:Tool')", r => (r.GetString(0), r.GetString(1)))
            .ToDictionary(x => x.Item1, x => x.Item2);

    // Die Anbindung zählt nur für das Tool, für das sie gespeichert wurde.
    private static bool HasApi(Dictionary<string, string> settings, ItsmTool tool) =>
        settings.GetValueOrDefault("Heat:Url", "").Length > 0 && settings.GetValueOrDefault("Heat:ApiKey", "").Length > 0
            && (settings.GetValueOrDefault("Heat:ApiTool") ?? ItsmTools.Ivanti) == tool.Id && tool.Api.Length > 0;

    /// <summary>Nur die Frage «Ticket-System verbunden?», ohne alle Changes zu laden.</summary>
    public static bool IsActive(Db db)
    {
        var settings = Settings(db);
        return HasApi(settings, ItsmTools.Get(settings.GetValueOrDefault(ItsmTools.KeyTool)))
            || db.Query("SELECT COUNT(*) FROM heat_changes", r => r.GetInt64(0)).Single() > 0;
    }

    public static HeatState Load(Db db)
    {
        var settings = Settings(db);
        var tool = ItsmTools.Get(settings.GetValueOrDefault(ItsmTools.KeyTool));
        var rows = db.Query("SELECT number, status, source, fetched_at FROM heat_changes", r => (r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)));
        var hasApi = HasApi(settings, tool);
        var last = db.Query("SELECT ts, source FROM heat_runs WHERE ok=1 ORDER BY id DESC LIMIT 1", r => (r.GetString(0), r.GetString(1))).FirstOrDefault();
        DateTime? at = last.Item1 is { } ts && DateTime.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : null;
        return new HeatState(hasApi || rows.Count > 0, rows.ToDictionary(x => x.Item1, x => x.Item2),
            HeatSettings.ParseStatuses(settings.GetValueOrDefault("Heat:ApprovedStatuses") ?? tool.DefaultApproved),
            at, last.Item2 ?? "")
        {
            FetchedAt = rows.Where(x => DateTime.TryParse(x.Item4, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _))
                .ToDictionary(x => x.Item1, x => DateTime.Parse(x.Item4, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)),
        };
    }

    /// <summary>Wann jeder Change zuletzt gelesen wurde. Ein Abgleich oder Import, der einen Change nicht enthält, macht ihn nicht frisch.</summary>
    public IReadOnlyDictionary<string, DateTime> FetchedAt { get; init; } = new Dictionary<string, DateTime>();

    public bool IsStale(string number, DateTime now) => FetchedAt.TryGetValue(number, out var at) && now - at > MaxAge;

    public static readonly HeatState Off = new(false, new Dictionary<string, string>(), [], null, "");

    public bool IsApproved(string number) =>
        Status.TryGetValue(number, out var s) && Approved.Contains(s, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Speichert gelesene Changes und protokolliert den Lauf. Statuswechsel stehen im Audit-Trail.</summary>
public static class HeatStore
{
    public static int Save(Db db, IReadOnlyCollection<HeatChange> changes, string source, string user, string detail, string tool = "")
    {
        var now = AppClock.UtcNow.ToString("o");
        // Ein Export auf einen Change aus dem Abgleich ändert nur die Zusatzspalten (fetched_at bleibt, es zählt der Abgleich).
        // Das Merkmal des Zwischenspeichers sähe eine gleich lange Änderung nicht: darum hier ausdrücklich verwerfen.
        try { return SaveCore(db, changes, source, user, detail, tool, now); }
        finally { TicketRows.Forget(db); }
    }

    private static int SaveCore(Db db, IReadOnlyCollection<HeatChange> changes, string source, string user, string detail, string tool, string now)
    {
        return db.Write(tx =>
        {
            var changed = 0;
            foreach (var c in changes)
            {
                var old = tx.Scalar("SELECT status FROM heat_changes WHERE number=$a", c.Number) as string;
                // Was der Abgleich direkt aus Heat gelesen hat, überschreibt eine hochgeladene Datei nicht:
                // über das Gate entscheidet dann weiter Heat selbst. Nur die Spalten der Datei kommen dazu.
                // Das gilt nur, solange der Abgleich den Change auch wirklich nachführt: Ist sein Stand veraltet (Anbindung
                // entfernt, Schlüssel abgelaufen) oder stammt er aus einem anderen Ticket-System, zählt wieder die Datei.
                var api = old is null ? default : tx.Read("SELECT source, fetched_at, tool FROM heat_changes WHERE number=$a",
                    r => (Source: r.GetString(0), At: r.GetString(1), Tool: r.GetString(2)), c.Number).FirstOrDefault();
                var apiCurrent = api.Source == "Heat"
                    && DateTime.TryParse(api.At, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var at)
                    && AppClock.UtcNow - at.ToUniversalTime() <= HeatState.MaxAge
                    && (tool.Length == 0 || api.Tool.Length == 0 || api.Tool == tool);
                if (source == "Export" && apiCurrent)
                {
                    if (c.Extra is not null) tx.Exec("UPDATE heat_changes SET extra=$a WHERE number=$b", JsonSerializer.Serialize(c.Extra), c.Number);
                    if (tool.Length > 0) tx.Exec("UPDATE heat_changes SET tool=$a WHERE number=$b AND tool=''", tool, c.Number);
                    continue;
                }
                var extra = c.Extra is null ? "" : JsonSerializer.Serialize(c.Extra);
                // Gibt es den Change schon, bleibt die Quelle «Heat» gegenüber einem Export, und ohne neue Spalten die bisherigen.
                tx.Exec(old is null
                    ? "INSERT INTO heat_changes(number, status, subject, source, fetched_at, extra, tool) VALUES($a,$b,$c,$d,$e,CASE WHEN $f='' THEN '{}' ELSE $f END,$g)"
                    : """
                      UPDATE heat_changes SET status=$b, subject=$c, fetched_at=$e,
                        source=$d,
                        extra=CASE WHEN $f='' THEN extra ELSE $f END,
                        tool=CASE WHEN $g='' THEN tool ELSE $g END
                      WHERE number=$a
                      """, c.Number, c.Status, c.Subject.Length > 300 ? c.Subject[..300] : c.Subject, source, now, extra, tool);
                if (old != c.Status)
                {
                    changed++;
                    tx.Audit(user, "Ticket-Status übernommen", $"Change {c.Number}: {(old is null ? "neu" : old)} → {c.Status} ({source})");
                }
            }
            tx.Exec("INSERT INTO heat_runs(ts, source, ok, count, message) VALUES($a,$b,1,$c,$d)", now, source, changes.Count, detail);
            return changed;
        });
    }

    /// <summary>Nach einem Export-Import: entfernt aus dem Export stammende Tickets, die nicht mehr in der Datei stehen und
    /// in keinem Eintrag vorkommen. So bleiben keine falsch gelesenen oder veralteten Zeilen liegen. Changes aus dem
    /// API-Abgleich bleiben unberührt. Gibt die entfernten Nummern zurück.</summary>
    public static string[] RemoveMissing(Db db, bool incidents, IReadOnlyCollection<HeatChange> keep, bool dryRun = false) =>
        RemoveMissing(db, incidents ? "incidents" : "changes", keep, dryRun);

    /// <summary>Wie oben, für eine Art: «changes», «incidents» oder «problems».</summary>
    public static string[] RemoveMissing(Db db, string kind, IReadOnlyCollection<HeatChange> keep, bool dryRun = false) => db.Write(tx =>
    {
        var table = HeatNames.Table(kind);
        Func<string, string[]> numbersOf = kind == "incidents" ? HeatSettings.IncidentNumbers : kind == "problems" ? HeatSettings.ProblemNumbers : HeatSettings.Numbers;
        var refs = tx.Read("SELECT reference FROM entries WHERE reference<>''", r => r.GetString(0))
            .SelectMany(numbersOf).ToHashSet();
        var keepSet = keep.Select(c => c.Number).ToHashSet();
        var gone = tx.Read($"SELECT number FROM {table}" + (kind == "changes" ? " WHERE source='Export'" : ""), r => r.GetString(0))
            .Where(n => !keepSet.Contains(n) && !refs.Contains(n)).ToArray();
        if (!dryRun) foreach (var n in gone) tx.Exec($"DELETE FROM {table} WHERE number=$a", n);
        return gone;
    });

    /// <summary>Speichert Incidents aus einem Export. Sie zählen nicht für das Gate und schreiben darum keinen Abgleich-Lauf.</summary>
    public static int SaveIncidents(Db db, IReadOnlyCollection<HeatChange> incidents, string tool = "") => SaveTickets(db, "heat_incidents", incidents, tool);

    /// <summary>Speichert Problems aus einem Export. Wie Incidents: zählen nicht für das Gate.</summary>
    public static int SaveProblems(Db db, IReadOnlyCollection<HeatChange> problems, string tool = "") => SaveTickets(db, "heat_problems", problems, tool);

    private static int SaveTickets(Db db, string table, IReadOnlyCollection<HeatChange> incidents, string tool)
    {
        var now = AppClock.UtcNow.ToString("o");
        return db.Write(tx =>
        {
            var added = 0;
            foreach (var c in incidents)
            {
                if (tx.Scalar($"SELECT 1 FROM {table} WHERE number=$a", c.Number) is null) added++;
                tx.Upsert(table, ["number"], ["number", "status", "subject", "fetched_at", "extra", "tool"], c.Number, c.Status, c.Subject.Length > 300 ? c.Subject[..300] : c.Subject, now, JsonSerializer.Serialize(c.Extra ?? new Dictionary<string, string>()), tool);
            }
            return added;
        });
    }

    public static void Failed(Db db, string source, string message) =>
        db.Write(tx => { tx.Exec("INSERT INTO heat_runs(ts, source, ok, count, message) VALUES($a,$b,0,0,$c)", AppClock.UtcNow.ToString("o"), source, message); return 0; });

    /// <summary>Alle Ticketnummern aus Einträgen von Releases, die nicht archiviert sind.</summary>
    public static string[] OpenNumbers(Db db) =>
        db.Query("SELECT e.reference FROM entries e JOIN releases r ON r.id=e.release_id WHERE r.archived_at='' AND e.reference<>''", r => r.GetString(0))
            .SelectMany(HeatSettings.Numbers).Distinct().ToArray();
}

/// <summary>Die direkten Anbindungen, je eine pro Tool mit API.</summary>
public sealed record ItsmClients(HeatClient Ivanti, ServiceNowClient ServiceNow, JiraClient Jira)
{
    /// <summary>Verbindungstest für das Tool der Einstellungen. <c>null</c>, wenn das Tool keine Anbindung hat.</summary>
    public Task<HeatResult>? Test(HeatSettings s, string secret, CancellationToken ct) => s.Tool switch
    {
        ItsmTools.Ivanti => Ivanti.Test(s.Host, secret, ct),
        ItsmTools.ServiceNow => ServiceNow.Test(s, secret, ct),
        ItsmTools.Jira => Jira.Test(s, secret, ct),
        _ => null,
    };

    public Task<List<HeatChange>> Fetch(HeatSettings s, string secret, IReadOnlyCollection<string> numbers, CancellationToken ct) => s.Tool switch
    {
        ItsmTools.ServiceNow => ServiceNow.Fetch(s, secret, numbers, ct),
        ItsmTools.Jira => Jira.Fetch(s, secret, numbers, ct),
        _ => Ivanti.Fetch(s.Host, secret, numbers, ct),
    };
}

/// <summary>Gleicht regelmässig mit dem Ticket-System ab, wenn eine Anbindung eingerichtet ist. Nach einem Fehler beim nächsten Intervall erneut.</summary>
public sealed class HeatScheduler(Db db, IDataProtectionProvider dp, IServiceProvider sp, ILogger<HeatScheduler> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        DateTime last = DateTime.MinValue;
        while (!stop.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromMinutes(1), stop); } catch (TaskCanceledException) { return; }
            try
            {
                var s = HeatSettings.Load(db, dp);
                if (!s.Configured || AppClock.UtcNow - last < TimeSpan.FromMinutes(s.IntervalMinutes)) continue;
                last = AppClock.UtcNow;
                await SyncNow(db, sp.GetRequiredService<ItsmClients>(), s, "System", stop);
            }
            catch (Exception x) when (x is not OperationCanceledException) { log.LogWarning(x, "Abgleich mit dem Ticket-System fehlgeschlagen"); }
        }
    }

    public static async Task<(bool Ok, string Message, int Count)> SyncNow(Db db, ItsmClients clients, HeatSettings s, string user, CancellationToken ct)
    {
        var tool = ItsmTools.Get(s.Tool);
        if (db.IsDemo) return (false, "Im Demo-Modus fragt die App das Ticket-System nicht ab.", 0);
        if (!s.Configured) return (false, tool.Api.Length == 0 ? $"Für {tool.Name} gibt es keine direkte Anbindung. Bitte den Export importieren." : "Die Anbindung an das Ticket-System ist nicht eingerichtet.", 0);
        var numbers = HeatStore.OpenNumbers(db);
        try
        {
            if (await NetGuard.HeatProblem(s.Host, ct) is { } local) throw new HeatException(local);
            var list = await clients.Fetch(s, s.ApiKey!, numbers, ct);
            var missing = numbers.Length - list.Select(c => c.Number).Distinct().Count();
            var msg = $"{list.Count} Changes aus {tool.Name} gelesen" + (missing > 0 ? $", {missing} nicht gefunden" : "");
            HeatStore.Save(db, list, "Heat", user, msg, tool.Id);
            return (true, msg, list.Count);
        }
        catch (HeatException x)
        {
            HeatStore.Failed(db, "Heat", x.Message);
            return (false, x.Message, 0);
        }
    }
}
