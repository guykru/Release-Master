using System.Globalization;
using System.Net;
using System.Security.Authentication;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;

namespace ReleaseMaster.Domain;

/// <summary>
/// Einstellungen der Heat-Anbindung (Ivanti Service Manager, Cloud oder eigener Server). Der API-Schlüssel ist hier im
/// Klartext, gespeichert wird er mit Data Protection geschützt und nie an den Browser zurückgegeben.
/// </summary>
public sealed record HeatSettings(string Variant, string Host, string? ApiKey, bool KeyUnreadable, int IntervalMinutes, string[] ApprovedStatuses)
{
    public const string Cloud = "Cloud", Server = "Server";
    public const string Purpose = "ReleaseMaster.Heat.ApiKey";
    public const string KeyVariant = "Heat:Variant", KeyHost = "Heat:Url", KeyApiKey = "Heat:ApiKey",
        KeyInterval = "Heat:IntervalMinutes", KeyApproved = "Heat:ApprovedStatuses";
    public const string DefaultApproved = "Approved, Scheduled, Implemented";

    public bool Configured => Host.Length > 0 && ApiKey is not null;

    public static HeatSettings Load(Db db, IDataProtectionProvider dp)
    {
        var v = db.Query("SELECT key, value FROM settings WHERE key LIKE 'Heat:%'", r => (r.GetString(0), r.GetString(1)))
            .ToDictionary(x => x.Item1, x => x.Item2);
        string? key = null;
        var stored = v.GetValueOrDefault(KeyApiKey) ?? "";
        if (stored.Length > 0)
        {
            try { key = dp.CreateProtector(Purpose).Unprotect(stored); }
            catch (System.Security.Cryptography.CryptographicException) { key = null; }
        }
        return new HeatSettings(
            v.GetValueOrDefault(KeyVariant) == Server ? Server : Cloud,
            v.GetValueOrDefault(KeyHost) ?? "",
            key, key is null && stored.Length > 0,
            int.TryParse(v.GetValueOrDefault(KeyInterval), out var m) && m is >= 5 and <= 1440 ? m : 15,
            ParseStatuses(v.GetValueOrDefault(KeyApproved) ?? DefaultApproved));
    }

    public const string KeyAgain = "Die Adresse ist neu. Bitte den API-Schlüssel noch einmal eingeben: der gespeicherte Schlüssel wird nur an die bisherige Adresse gesendet.";

    public static string[] ParseStatuses(string s) =>
        s.Split((char[])[',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>Prüft die Adresse: nur der Host (optional mit Port), ohne https:// und ohne Pfad. Gibt die Fehlermeldung zurück oder null.</summary>
    public static string? HostProblem(string variant, string host)
    {
        if (host.Length == 0) return null;
        if (host.Contains("://", StringComparison.Ordinal)) return "Bitte nur den Servernamen eingeben, ohne https://.";
        if (host.IndexOfAny(['/', '?', '#', ' ', '@', '\\']) >= 0) return "Bitte nur den Servernamen eingeben, ohne Pfad.";
        if (host.Length > 253 || Uri.CheckHostName(host.Split(':')[0]) == UriHostNameType.Unknown
            || (host.Contains(':') && !(host.Split(':') is [_, var p] && int.TryParse(p, out var port) && port is > 0 and < 65536)))
            return "Das ist kein gültiger Servername.";
        if (variant == Cloud && !host.Split(':')[0].EndsWith(".ivanticloud.com", StringComparison.OrdinalIgnoreCase))
            return "Eine Ivanti-Cloud-Adresse endet auf .ivanticloud.com, z. B. firma.ivanticloud.com.";
        return null;
    }

    /// <summary>Ticketnummern aus dem Feld «Heat-Ticket», z. B. «CHG 4711» oder «4711, 4712». Nur Zahlen ab drei Stellen.
    /// Nummern mit «INC» oder «PRB» davor sind Incidents und Problems und zählen hier nicht.</summary>
    public static string[] Numbers(string reference) =>
        Regex.Matches(reference ?? "", @"(?<!(?:INC|PRB|PROBLEM)[\s\-#:]*\d*)\d{3,10}", RegexOptions.IgnoreCase).Select(m => m.Value.TrimStart('0')).Where(n => n.Length > 0).Distinct().ToArray();

    /// <summary>Incident-Nummern aus dem Feld «Heat-Ticket»: Zahlen mit «INC» davor, z. B. «INC 12345».</summary>
    public static string[] IncidentNumbers(string reference) =>
        Regex.Matches(reference ?? "", @"INC[\s\-#:]*(\d{3,10})", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value.TrimStart('0')).Where(n => n.Length > 0).Distinct().ToArray();

    /// <summary>Problem-Nummern aus dem Feld «Heat-Ticket»: Zahlen mit «PRB» (oder «Problem») davor, z. B. «PRB 2031».</summary>
    public static string[] ProblemNumbers(string reference) =>
        Regex.Matches(reference ?? "", @"(?:PRB|PROBLEM)[\s\-#:]*(\d{3,10})", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value.TrimStart('0')).Where(n => n.Length > 0).Distinct().ToArray();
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
                    Ok("perm", "Rechte reichen", "Change-Requests sind lesbar. Release Master schreibt nie etwas nach Heat.")], list.Count);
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
            catch (Exception x) when (x is HttpRequestException or TaskCanceledException or AuthenticationException) { throw new HeatException("Heat ist nicht erreichbar: " + x.Message); }
            using (res)
            {
                if (!res.IsSuccessStatusCode) throw new HeatException($"Heat antwortet mit {(int)res.StatusCode} {res.ReasonPhrase}. Verbindungstest unter Einstellungen › Heat-Anbindung ausführen.");
                try { all.AddRange(Parse(await res.Content.ReadAsStringAsync(ct))); }
                catch (JsonException) { throw new HeatException("Die Antwort von Heat ist kein gültiges JSON."); }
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

    public static HeatState Load(Db db)
    {
        var settings = db.Query("SELECT key, value FROM settings WHERE key IN ('Heat:Url','Heat:ApiKey','Heat:ApprovedStatuses')", r => (r.GetString(0), r.GetString(1)))
            .ToDictionary(x => x.Item1, x => x.Item2);
        var rows = db.Query("SELECT number, status, source, fetched_at FROM heat_changes", r => (r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)));
        var hasApi = settings.GetValueOrDefault("Heat:Url", "").Length > 0 && settings.GetValueOrDefault("Heat:ApiKey", "").Length > 0;
        var last = db.Query("SELECT ts, source FROM heat_runs WHERE ok=1 ORDER BY id DESC LIMIT 1", r => (r.GetString(0), r.GetString(1))).FirstOrDefault();
        DateTime? at = last.Item1 is { } ts && DateTime.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : null;
        return new HeatState(hasApi || rows.Count > 0, rows.ToDictionary(x => x.Item1, x => x.Item2),
            HeatSettings.ParseStatuses(settings.GetValueOrDefault("Heat:ApprovedStatuses") ?? HeatSettings.DefaultApproved),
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
    public static int Save(Db db, IReadOnlyCollection<HeatChange> changes, string source, string user, string detail)
    {
        var now = DateTime.UtcNow.ToString("o");
        return db.Write(tx =>
        {
            var changed = 0;
            foreach (var c in changes)
            {
                var old = tx.Scalar("SELECT status FROM heat_changes WHERE number=$a", c.Number) as string;
                // Was der Abgleich direkt aus Heat gelesen hat, überschreibt eine hochgeladene Datei nicht:
                // über das Gate entscheidet dann weiter Heat selbst. Nur die Spalten der Datei kommen dazu.
                if (source == "Export" && old is not null && tx.Scalar("SELECT source FROM heat_changes WHERE number=$a", c.Number) as string == "Heat")
                {
                    if (c.Extra is not null) tx.Exec("UPDATE heat_changes SET extra=$a WHERE number=$b", JsonSerializer.Serialize(c.Extra), c.Number);
                    continue;
                }
                var extra = c.Extra is null ? "" : JsonSerializer.Serialize(c.Extra);
                tx.Exec("""
                    INSERT INTO heat_changes(number, status, subject, source, fetched_at, extra) VALUES($a,$b,$c,$d,$e,CASE WHEN $f='' THEN '{}' ELSE $f END)
                    ON CONFLICT(number) DO UPDATE SET status=excluded.status, subject=excluded.subject, fetched_at=excluded.fetched_at,
                      source=CASE WHEN heat_changes.source='Heat' AND excluded.source='Export' THEN 'Heat' ELSE excluded.source END,
                      extra=CASE WHEN $f='' THEN heat_changes.extra ELSE excluded.extra END
                    """, c.Number, c.Status, c.Subject.Length > 300 ? c.Subject[..300] : c.Subject, source, now, extra);
                if (old != c.Status)
                {
                    changed++;
                    tx.Audit(user, "Heat-Status übernommen", $"Change {c.Number}: {(old is null ? "neu" : old)} → {c.Status} ({source})");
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
    public static int SaveIncidents(Db db, IReadOnlyCollection<HeatChange> incidents) => SaveTickets(db, "heat_incidents", incidents);

    /// <summary>Speichert Problems aus einem Export. Wie Incidents: zählen nicht für das Gate.</summary>
    public static int SaveProblems(Db db, IReadOnlyCollection<HeatChange> problems) => SaveTickets(db, "heat_problems", problems);

    private static int SaveTickets(Db db, string table, IReadOnlyCollection<HeatChange> incidents)
    {
        var now = DateTime.UtcNow.ToString("o");
        return db.Write(tx =>
        {
            var added = 0;
            foreach (var c in incidents)
            {
                if (tx.Scalar($"SELECT 1 FROM {table} WHERE number=$a", c.Number) is null) added++;
                tx.Exec($"""
                    INSERT INTO {table}(number, status, subject, fetched_at, extra) VALUES($a,$b,$c,$d,$e)
                    ON CONFLICT(number) DO UPDATE SET status=excluded.status, subject=excluded.subject, fetched_at=excluded.fetched_at, extra=excluded.extra
                    """, c.Number, c.Status, c.Subject.Length > 300 ? c.Subject[..300] : c.Subject, now, JsonSerializer.Serialize(c.Extra ?? new Dictionary<string, string>()));
            }
            return added;
        });
    }

    public static void Failed(Db db, string source, string message) =>
        db.Write(tx => { tx.Exec("INSERT INTO heat_runs(ts, source, ok, count, message) VALUES($a,$b,0,0,$c)", DateTime.UtcNow.ToString("o"), source, message); return 0; });

    /// <summary>Alle Ticketnummern aus Einträgen von Releases, die nicht archiviert sind.</summary>
    public static string[] OpenNumbers(Db db) =>
        db.Query("SELECT e.reference FROM entries e JOIN releases r ON r.id=e.release_id WHERE r.archived_at='' AND e.reference<>''", r => r.GetString(0))
            .SelectMany(HeatSettings.Numbers).Distinct().ToArray();
}

/// <summary>Gleicht regelmässig mit Heat ab, wenn ein Schlüssel hinterlegt ist. Nach einem Fehler beim nächsten Intervall erneut.</summary>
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
                if (!s.Configured || DateTime.UtcNow - last < TimeSpan.FromMinutes(s.IntervalMinutes)) continue;
                last = DateTime.UtcNow;
                await SyncNow(db, sp.GetRequiredService<HeatClient>(), s, "System", stop);
            }
            catch (Exception x) when (x is not OperationCanceledException) { log.LogWarning(x, "Heat-Abgleich fehlgeschlagen"); }
        }
    }

    public static async Task<(bool Ok, string Message, int Count)> SyncNow(Db db, HeatClient client, HeatSettings s, string user, CancellationToken ct)
    {
        if (!s.Configured) return (false, "Die Heat-Anbindung ist nicht eingerichtet.", 0);
        var numbers = HeatStore.OpenNumbers(db);
        try
        {
            if (await NetGuard.HeatProblem(s.Host, ct) is { } local) throw new HeatException(local);
            var list = await client.Fetch(s.Host, s.ApiKey!, numbers, ct);
            var missing = numbers.Length - list.Select(c => c.Number).Distinct().Count();
            var msg = $"{list.Count} Changes gelesen" + (missing > 0 ? $", {missing} nicht gefunden" : "");
            HeatStore.Save(db, list, "Heat", user, msg);
            return (true, msg, list.Count);
        }
        catch (HeatException x)
        {
            HeatStore.Failed(db, "Heat", x.Message);
            return (false, x.Message, 0);
        }
    }
}
