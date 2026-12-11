using System.Text.Json;
using System.Text.RegularExpressions;
using ReleaseMaster.Api;

namespace ReleaseMaster.Domain;

/// <summary>Ein vorgeschlagener Treffer: die Applikation, der Wert aus Heat und welche Tickets ihn nennen.</summary>
public sealed record AppHit(long AppId, string Name, string Version, string Owner, string Matched, string Column, string Match, string[] Tickets);

/// <summary>Ein Wert aus Heat, der zu keiner oder zu mehreren Applikationen passt.</summary>
public sealed record AppUnclear(string Value, string Reason, string[] Candidates, string[] Tickets);

public sealed record AppSuggestion(string[] Columns, bool Auto, int TicketCount, List<AppHit> Hits, List<AppUnclear> Unclear, List<string> Notes);

/// <summary>
/// Schlägt aus den an ein Release angehängten Heat-Tickets (Changes, Incidents, Problems) Applikationen vor. Gelesen
/// werden die Spalten, die in den Einstellungen stehen (Service, CI, Technology …), sonst erkennt die App passende Spalten
/// selbst. Die Werte werden mit der Applikationsliste des Kunden verglichen (Name, Kurzname/Alias; ohne Gross-/Kleinschreibung).
/// Nichts wird verknüpft: ein Vorschlag wird erst durch eine Person bestätigt.
/// </summary>
public static class AppSuggest
{
    public const string SettingKey = "AppSuggest:Columns";
    public const int MaxUnclear = 30;

    /// <summary>Spaltennamen (Teilwort), die wahrscheinlich eine Applikation oder einen Dienst nennen.</summary>
    public static readonly string[] AutoWords = ["service", "dienst", "configuration item", "config item", "ci name", "ci ", "technology", "technologie",
        "application", "applikation", "anwendung", "system", "produkt", "product", "affected"];

    /// <summary>Spalten, die nie eine Applikation nennen, auch wenn ein Teilwort passt.</summary>
    private static readonly string[] AutoSkip = ["status", "priority", "owner", "team", "customer", "kunde", "date", "datum", "created", "level", "category", "request"];

    private static readonly string[] AliasKeys = ["kurzname", "alias", "short name", "shortname", "abkürzung", "synonym", "synonyme", "aliases"];

    public static string[] ParseColumns(string s) =>
        (s ?? "").Split((char[])[',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static string[] Columns(Db db) =>
        ParseColumns(db.Query("SELECT value FROM settings WHERE key=$a", r => r.GetString(0), SettingKey).FirstOrDefault() ?? "");

    /// <summary>Welche Spalten gelesen werden: die eingestellten, sonst die automatisch erkannten aus den Tickets.</summary>
    public static string[] UsedColumns(string[] configured, IEnumerable<IReadOnlyDictionary<string, string>> rows)
    {
        if (configured.Length > 0) return configured;
        var keys = rows.SelectMany(r => r.Keys).Select(k => k.Trim()).Where(k => k.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);
        return keys.Where(k => AutoWords.Any(w => k.Contains(w, StringComparison.OrdinalIgnoreCase)) && !AutoSkip.Any(w => k.Contains(w, StringComparison.OrdinalIgnoreCase))).ToArray();
    }

    /// <summary>Einzelwerte aus einer Zelle: getrennt durch Semikolon, Komma, senkrechten Strich oder Zeilenumbruch.</summary>
    public static IEnumerable<string> Values(string cell) =>
        Regex.Split(cell ?? "", @"[;,|\r\n]+").Select(v => v.Trim().Trim('"', '\'', '«', '»')).Where(v => v.Length > 0 && v.Length <= 200).Distinct(StringComparer.OrdinalIgnoreCase);

    private static string Norm(string s) => Regex.Replace(s ?? "", @"\s+", " ").Trim().ToLowerInvariant();

    private static Dictionary<string, string> Parse(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    private static IEnumerable<string> Aliases(AppRecord a) =>
        a.Extra.Where(kv => AliasKeys.Any(k => string.Equals(kv.Key.Trim(), k, StringComparison.OrdinalIgnoreCase))).SelectMany(kv => Values(kv.Value));

    /// <summary>Vorschläge für ein Release. Schon verknüpfte, ausser Betrieb gesetzte und gesperrte Applikationen fehlen.</summary>
    public static AppSuggestion Plan(Db db, long releaseId)
    {
        var r = ReleaseApi.Get(db, releaseId) ?? throw new InvalidOperationException("Release fehlt");
        var notes = new List<string>();
        var refs = db.Query("SELECT reference FROM entries WHERE release_id=$a AND reference<>''", x => x.GetString(0), releaseId);
        var tickets = new List<(string Label, Dictionary<string, string> Extra, string Subject)>();
        void Load(string table, string prefix, Func<string, string[]> numbers)
        {
            var wanted = refs.SelectMany(numbers).ToHashSet();
            if (wanted.Count == 0) return;
            foreach (var t in db.Query($"SELECT number, subject, extra FROM {table}", x => (Number: x.GetString(0), Subject: x.GetString(1), Extra: Parse(x.GetString(2)))))
                if (wanted.Contains(t.Number)) tickets.Add((prefix + " " + t.Number, t.Extra, t.Subject));
        }
        Load("heat_changes", "CHG", HeatSettings.Numbers);
        Load("heat_incidents", "INC", HeatSettings.IncidentNumbers);
        Load("heat_problems", "PRB", HeatSettings.ProblemNumbers);
        var configured = Columns(db);
        var cols = UsedColumns(configured, tickets.Select(t => (IReadOnlyDictionary<string, string>)t.Extra));
        var hits = new List<AppHit>();
        var unclear = new List<AppUnclear>();
        if (tickets.Count == 0)
        {
            notes.Add("Im Release steht noch kein Heat-Ticket. Changes, Incidents oder Problems zuerst anhängen.");
            return new(cols, configured.Length == 0, 0, hits, unclear, notes);
        }
        if (cols.Length == 0)
        {
            notes.Add("In den Tickets wurde keine Spalte mit Applikation oder Service erkannt. Unter «Spalten festlegen» die Spalte(n) eintragen, z. B. Service oder Configuration Item.");
            return new(cols, configured.Length == 0, tickets.Count, hits, unclear, notes);
        }

        var linked = db.Query("SELECT app_id FROM release_apps WHERE release_id=$a", x => x.GetInt64(0), releaseId).ToHashSet();
        var held = db.Query("SELECT id FROM applications WHERE hold_until>=$a", x => x.GetInt64(0), DateTime.Now.ToString("yyyy-MM-dd")).ToHashSet();
        var all = Apps.All(db).Where(a => (r.Customer.Length == 0 || a.Customer.Equals(r.Customer, StringComparison.OrdinalIgnoreCase)) && a.F["status"] != "Ausser Betrieb").ToList();

        // Wert → (Spalte, Tickets)
        var seen = new Dictionary<string, (string Value, string Column, List<string> Tickets)>();
        foreach (var t in tickets)
            foreach (var c in cols)
                foreach (var kv in t.Extra.Where(kv => string.Equals(kv.Key.Trim(), c, StringComparison.OrdinalIgnoreCase)))
                    foreach (var v in Values(kv.Value))
                    {
                        var k = Norm(v);
                        if (!seen.TryGetValue(k, out var s)) seen[k] = s = (v, kv.Key.Trim(), []);
                        if (!s.Tickets.Contains(t.Label)) s.Tickets.Add(t.Label);
                    }

        var skippedLinked = new HashSet<string>(); var skippedHeld = new List<string>();
        foreach (var (key, s) in seen.OrderBy(x => x.Value.Value, StringComparer.OrdinalIgnoreCase))
        {
            // 1 gleicher Name oder Kurzname, 2 Name als ganzes Wort im Wert («SAP ERP Produktion» enthält «SAP ERP»).
            var exact = all.Where(a => Norm(a.Name) == key || Aliases(a).Any(x => Norm(x) == key)).ToList();
            var how = "Name gleich";
            if (exact.Count == 0)
            {
                exact = all.Where(a => (a.Name.Length >= 4 && Verify.Mentions(s.Value, a.Name)) || Aliases(a).Any(x => x.Length >= 3 && Verify.Mentions(s.Value, x))).ToList();
                how = "Name im Wert enthalten";
                // Enthält der Wert mehrere Namen, gewinnt der längste, sonst bleibt es mehrdeutig.
                if (exact.Count > 1 && exact.OrderByDescending(a => a.Name.Length).ToList() is { } o && o[0].Name.Length > o[1].Name.Length && o[1].Name.Length * 2 < o[0].Name.Length) exact = [o[0]];
            }
            if (exact.Count == 0)
            {
                if (unclear.Count < MaxUnclear) unclear.Add(new(s.Value, "Keine passende Applikation beim Kunden", [], s.Tickets.ToArray()));
                continue;
            }
            if (exact.Count > 1)
            {
                unclear.Add(new(s.Value, "Mehrere Applikationen passen", exact.Select(a => a.Name).ToArray(), s.Tickets.ToArray()));
                continue;
            }
            var app = exact[0];
            if (linked.Contains(app.Id)) { skippedLinked.Add(app.Name); continue; }
            if (held.Contains(app.Id)) { skippedHeld.Add(app.Name); continue; }
            var existing = hits.FindIndex(h => h.AppId == app.Id);
            if (existing >= 0) hits[existing] = hits[existing] with { Tickets = hits[existing].Tickets.Union(s.Tickets).ToArray() };
            else hits.Add(new(app.Id, app.Name, app.F["version"], app.F["owner"], s.Value, s.Column, how, s.Tickets.ToArray()));
        }
        if (skippedHeld.Count > 0) notes.Add("Gesperrt, deshalb nicht vorgeschlagen: " + string.Join(", ", skippedHeld.Distinct()) + ".");
        if (skippedLinked.Count > 0) notes.Add(skippedLinked.Count + " genannte Applikation(en) sind schon im Release.");
        if (seen.Count == 0) notes.Add("Die Spalten " + string.Join(", ", cols.Select(c => "«" + c + "»")) + " sind in den angehängten Tickets leer oder fehlen.");
        return new(cols, configured.Length == 0, tickets.Count, hits, unclear, notes);
    }
}
