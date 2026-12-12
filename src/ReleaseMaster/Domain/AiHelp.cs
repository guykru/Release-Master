using System.Text.Json;
using System.Text.RegularExpressions;

namespace ReleaseMaster.Domain;

/// <summary>Ein Fund beim Prüfen eines Texts. Source: «Regel» (auf diesem Server) oder «KI» (Vorschlag des Assistenten).</summary>
public sealed record TextIssue(string Text, string Reason, string Suggestion, string Source);

/// <summary>Vorschlag für die Felder eines Eintrags. Nur Werte aus den erlaubten Listen.</summary>
public sealed record FieldHint(string Category, string ImpactLevel, string Downtime, string Reason);

/// <summary>Vorschlag für den Kurznamen eines Heat-Tickets.</summary>
public sealed record NameHint(string Number, string Title);

/// <summary>Ein Heat-Change, der laut Assistent zum Release passt.</summary>
public sealed record HeatHint(string Number, string Subject, string Reason);

/// <summary>
/// KI-Hilfen überall in der App. Gemeinsame Grundsätze: Nur das nötige Feld geht an das Sprachmodell, Personen, E-Mail-
/// Adressen und Telefonnummern sind maskiert. Antworten werden streng geprüft und sind nur Vorschläge: gespeichert wird erst
/// mit «Übernehmen» über die gewohnten Schnittstellen. Der Administrator schaltet jede Hilfe einzeln ab.
/// </summary>
public static class AiHelp
{
    public const string Text = "text", Check = "check", Fields = "fields", Heat = "heat", Summary = "summary", Names = "names", Notes = "notes", Ask = "ask";
    public static readonly string[] All = [Text, Check, Fields, Heat, Summary, Names, Notes, Ask];
    public static readonly Dictionary<string, string> Labels = new()
    {
        [Text] = "Fach- und Management-Text formulieren", [Check] = "Kundentext prüfen (Fachjargon, interne Namen)",
        [Fields] = "Kategorie und Auswirkung vorschlagen", [Heat] = "Passende Heat-Changes zu einem Release finden",
        [Summary] = "Zusammenfassung für die Geschäftsleitung", [Names] = "Kurznamen für Heat-Tickets vorschlagen",
        [Notes] = "Release Notes für drei Leser und fehlende Fachtexte entwerfen", [Ask] = "«Fragen Sie das Release» (Fragen mit Quellen, Aktionen als Vorschlag)",
    };
    public const string SettingKey = "Assistant:Helpers";
    public static readonly string DefaultSetting = string.Join(",", All);

    public static string[] Parse(string setting) =>
        setting.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(All.Contains).Distinct().ToArray();

    public const int MaxField = 1500, MaxEntries = 60, MaxChanges = 40;

    // ---------- Maskieren ----------
    private static readonly Regex Email = new(@"[\w.+-]+@[\w-]+(\.[\w-]+)+", RegexOptions.Compiled);
    private static readonly Regex Phone = new(@"(?<![\w.])(\+|0)\d[\d ()/-]{7,}\d", RegexOptions.Compiled);

    /// <summary>Ersetzt bekannte Personen (Namen und Benutzernamen aus der Benutzerliste, verantwortliche Personen) durch
    /// «Person 1», «Person 2» …, dazu E-Mail-Adressen und Telefonnummern. Gleiche Person, gleicher Platzhalter.</summary>
    public sealed class Masker(IEnumerable<string> people)
    {
        private readonly string[] _people = people.Select(p => p.Trim()).Where(p => p.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(p => p.Length).ToArray();
        private readonly Dictionary<string, string> _alias = new(StringComparer.OrdinalIgnoreCase);
        public int Count { get; private set; }

        /// <summary>Setzt die echten Namen wieder ein, nur hier auf dem Server (für die Anzeige der Antwort).</summary>
        public string Unmask(string? s)
        {
            if (string.IsNullOrEmpty(s) || _alias.Count == 0) return s ?? "";
            var back = _alias.ToDictionary(x => x.Value, x => x.Key);
            return Regex.Replace(s, @"\bPerson \d+\b", m => back.TryGetValue(m.Value, out var p) ? p : m.Value);
        }

        public string Mask(string? s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var r = Email.Replace(s, _ => { Count++; return "[E-Mail]"; });
            r = Phone.Replace(r, _ => { Count++; return "[Telefon]"; });
            foreach (var p in _people)
                r = Regex.Replace(r, @"(?<![\p{L}\d])" + Regex.Escape(p) + @"(?![\p{L}\d])", _ =>
                {
                    Count++;
                    if (!_alias.TryGetValue(p, out var a)) _alias[p] = a = "Person " + (_alias.Count + 1);
                    return a;
                }, RegexOptions.IgnoreCase);
            return r;
        }
    }

    public static Masker MaskerFor(Db db, IEnumerable<string>? more = null) =>
        new(db.Query("SELECT login, display FROM users", r => new[] { r.GetString(0), r.GetString(1) }).SelectMany(x => x)
            .Concat(db.Query("SELECT DISTINCT owner FROM entries WHERE owner<>''", r => r.GetString(0)))
            .Concat(db.Query("SELECT DISTINCT owner FROM applications WHERE owner<>''", r => r.GetString(0)))
            .Concat(more ?? []));

    private static string Cut(string? s, int max) { s = (s ?? "").Trim(); return s.Length > max ? s[..max] + " …" : s; }
    private static string One(string s, int max) => Cut(Regex.Replace(s ?? "", @"\s+", " ").Replace("ß", "ss"), max);

    // ---------- Text prüfen ----------

    private static readonly Regex Host = new(@"\b(?:[a-z][a-z0-9-]*\.)+(?:local|intern|internal|lan|corp|ch|com|net)\b|\b[a-z]{2,}-?(?:srv|db|app|sql|vm|web)\d*[a-z0-9-]*\b|\b(?:srv|db|sql|vm)[-_]?[a-z0-9]{2,}\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Ip = new(@"\b(?:\d{1,3}\.){3}\d{1,3}\b", RegexOptions.Compiled);
    private static readonly Regex Ticket = new(@"\b(?:CHG|INC|PRB|RFC|JIRA|[A-Z]{2,6})-?\s?\d{3,}\b", RegexOptions.Compiled);

    /// <summary>Feste Regeln für einen Text an Kunden. Laufen immer auf diesem Server, auch ohne Assistent.</summary>
    public static List<TextIssue> CheckRules(string text, IEnumerable<string> people)
    {
        var list = new List<TextIssue>();
        void Add(string t, string why, string sug) { if (!list.Any(x => x.Text.Equals(t, StringComparison.OrdinalIgnoreCase))) list.Add(new(t, why, sug, "Regel")); }
        foreach (Match m in Email.Matches(text)) Add(m.Value, "E-Mail-Adresse im Kundentext", "Allgemeine Kontaktstelle nennen oder weglassen");
        foreach (Match m in Phone.Matches(text)) Add(m.Value, "Telefonnummer im Kundentext", "Allgemeine Kontaktstelle nennen oder weglassen");
        foreach (var p in people.Select(p => p.Trim()).Where(p => p.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase))
            if (Regex.Match(text, @"(?<![\p{L}\d])" + Regex.Escape(p) + @"(?![\p{L}\d])", RegexOptions.IgnoreCase) is { Success: true } hit)
                Add(hit.Value, "Name einer Person im Kundentext", "Rolle oder Team statt Name");
        foreach (Match m in Ip.Matches(text)) Add(m.Value, "IP-Adresse", "Weglassen");
        foreach (Match m in Host.Matches(text)) if (!Email.IsMatch(m.Value) && !list.Any(x => x.Text.Contains(m.Value, StringComparison.OrdinalIgnoreCase)))
            Add(m.Value, "Sieht nach internem Server- oder Systemnamen aus", "Für Kunden verständlich umschreiben");
        foreach (Match m in Ticket.Matches(text)) Add(m.Value, "Interne Ticketnummer", "Weglassen, die Nummer steht im Feld «Heat-Ticket»");
        if (text.Contains('ß')) Add("ß", "In der Schweiz schreibt man «ss»", "ss");
        return list.Take(20).ToList();
    }

    public static (string System, string User) CheckPrompt(string maskedText) => (
        "Du prüfst einen Text, den eine Bank in der Schweiz ihren Kunden oder ihrem Fachbereich schickt. Finde Stellen, die Kunden nicht verstehen: " +
        "IT-Fachjargon, unerklärte Abkürzungen, interne System- oder Servernamen, technische Details ohne Nutzen. Personen sind schon maskiert (Person 1 usw.), " +
        "ignoriere die. Höchstens 8 Funde. Antworte nur mit JSON ohne weiteren Text: " +
        "{\"issues\":[{\"text\":\"genaue Stelle aus dem Text\",\"reason\":\"kurz, warum\",\"suggestion\":\"verständlicher Ersatz\"}]}. " +
        "Deutsch (Schweiz), «ss» statt «ß». Keine Funde: {\"issues\":[]}.",
        "Text:\n" + maskedText);

    /// <summary>Nur Funde, deren Stelle wirklich im gesendeten Text steht. Alles gekürzt und ohne «ß».</summary>
    public static List<TextIssue> ParseCheck(string answer, string maskedText)
    {
        var list = new List<TextIssue>();
        if (Json(answer) is not { } root || !root.TryGetProperty("issues", out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
        foreach (var x in arr.EnumerateArray().Take(8))
        {
            var t = Str(x, "text").Trim();
            if (t.Length == 0 || t.Length > 200 || !maskedText.Contains(t, StringComparison.OrdinalIgnoreCase)) continue;
            if (list.Any(i => i.Text.Equals(t, StringComparison.OrdinalIgnoreCase))) continue;
            list.Add(new(t, One(Str(x, "reason"), 200), One(Str(x, "suggestion"), 200), "KI"));
        }
        return list;
    }

    // ---------- Felder vorschlagen ----------

    public static (string System, string User) FieldsPrompt(string title, string description, string tech) => (
        "Du ordnest einen Eintrag in Release Notes einer Bank ein. Wähle genau einen Wert je Feld aus den Listen. " +
        $"category: {string.Join(" | ", Limits.Categories)}. impactLevel (Auswirkung auf Kunden): {string.Join(" | ", Risk.ImpactLevels)}. " +
        $"downtime (Unterbruch): {string.Join(" | ", Risk.Downtimes)}. " +
        "Antworte nur mit JSON ohne weiteren Text: {\"category\":\"…\",\"impactLevel\":\"…\",\"downtime\":\"…\",\"reason\":\"ein kurzer Satz\"}. " +
        "Unsicher: leeres Feld. Deutsch (Schweiz), «ss» statt «ß».",
        $"Titel: {title}\nBeschreibung: {description}\nTechnische Details: {tech}");

    public static FieldHint? ParseFields(string answer)
    {
        if (Json(answer) is not { } x) return null;
        string Pick(string p, string[] allowed) => allowed.FirstOrDefault(a => a.Equals(Str(x, p).Trim(), StringComparison.OrdinalIgnoreCase)) ?? "";
        var h = new FieldHint(Pick("category", Limits.Categories), Pick("impactLevel", Risk.ImpactLevels), Pick("downtime", Risk.Downtimes), One(Str(x, "reason"), 240));
        return h.Category.Length + h.ImpactLevel.Length + h.Downtime.Length == 0 ? null : h;
    }

    // ---------- Heat-Changes zum Release ----------

    public static (string System, string User) HeatPrompt(string release, string customer, IReadOnlyList<string> apps, IReadOnlyList<(string Number, string Subject, string Description)> changes) => (
        "Du hilfst beim Zusammenstellen eines Releases einer Bank. Unten stehen Applikationen des Releases und Changes aus dem Ticketsystem, " +
        "die noch keinem Release zugeordnet sind. Nenne die Changes, die klar zu diesen Applikationen passen, mit kurzer Begründung. " +
        "Im Zweifel weglassen. Antworte nur mit JSON ohne weiteren Text: {\"changes\":[{\"number\":\"4711\",\"reason\":\"…\"}]}. Deutsch (Schweiz), «ss» statt «ß».",
        $"Release: {release}\nKunde: {customer}\nApplikationen: {(apps.Count > 0 ? string.Join(", ", apps) : "(keine zugeordnet)")}\n\nChanges:\n" +
        string.Join("\n", changes.Select(c => $"{c.Number}: {c.Subject}" + (c.Description.Length > 0 ? " | " + c.Description : ""))));

    public static List<HeatHint> ParseHeat(string answer, IReadOnlyList<(string Number, string Subject, string Description)> sent)
    {
        var list = new List<HeatHint>();
        if (Json(answer) is not { } root || !root.TryGetProperty("changes", out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
        var known = sent.ToDictionary(c => c.Number, c => c.Subject);
        foreach (var x in arr.EnumerateArray())
        {
            var n = (x.ValueKind == JsonValueKind.Object && x.TryGetProperty("number", out var v) ? v.ToString() : "").Trim().TrimStart('0');
            if (!known.TryGetValue(n, out var subject) || list.Any(h => h.Number == n)) continue;
            list.Add(new(n, subject, One(Str(x, "reason"), 200)));
        }
        return list;
    }

    // ---------- Kurznamen für Heat-Tickets ----------

    public const int MaxNames = 40;

    public static (string System, string User) NamesPrompt(IReadOnlyList<(string Number, string Subject)> tickets) => (
        "Du gibst Tickets aus dem Ticketsystem einer Bank einen kurzen, verständlichen Namen für Release Notes. " +
        "Pro Ticket höchstens 60 Zeichen: zuerst das betroffene System oder Thema, dann Doppelpunkt, dann was gemacht wird und warum, " +
        "z. B. «PAM-Server: NetWrix-Überwachung einrichten». Keine Servernamen, Ticketnummern, Personennamen oder Abkürzungen, die Kunden nicht kennen. " +
        "Nichts erfinden, was nicht im Titel steht. Antworte nur mit JSON ohne weiteren Text: {\"names\":[{\"number\":\"4711\",\"title\":\"…\"}]}. " +
        "Deutsch (Schweiz), «ss» statt «ß».",
        "Tickets:\n" + string.Join("\n", tickets.Select(t => $"{t.Number}: {t.Subject}")));

    public static List<NameHint> ParseNames(string answer, IReadOnlyList<(string Number, string Subject)> sent)
    {
        var list = new List<NameHint>();
        if (Json(answer) is not { } root || !root.TryGetProperty("names", out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
        var known = sent.Select(t => t.Number).ToHashSet();
        foreach (var x in arr.EnumerateArray())
        {
            var n = (x.ValueKind == JsonValueKind.Object && x.TryGetProperty("number", out var v) ? v.ToString() : "").Trim().TrimStart('0');
            var title = One(Str(x, "title"), 200).Trim().Trim('«', '»', '"');
            if (!known.Contains(n) || title.Length == 0 || list.Any(h => h.Number == n)) continue;
            // Maskierte Platzhalter gehören nicht in einen Namen.
            if (title.Contains("Person ", StringComparison.Ordinal) || title.Contains("[E-Mail]") || title.Contains("[Telefon]")) continue;
            list.Add(new(n, HeatNames.Cut(title, HeatNames.MaxLength)));
        }
        return list;
    }

    // ---------- Zusammenfassung ----------

    public static (string System, string User) SummaryPrompt(string release, string customer, string planned, IReadOnlyList<(string Category, string Title, string Text)> items) => (
        "Du schreibst für eine Bank in der Schweiz die Zusammenfassung eines Releases für das Deckblatt der Release Notes und die Geschäftsleitung. " +
        "Höchstens drei Sätze: was sich für Kunden und Mitarbeitende ändert, ob etwas zu tun ist, und das wichtigste Risiko, falls es eines gibt. " +
        "Sachlich, ohne IT-Fachbegriffe, ohne Aufzählung, ohne Anrede und Überschrift. Deutsch (Schweiz), «ss» statt «ß». Antworte nur mit dem Text.",
        $"Release: {release}\nKunde: {customer}\nEinführung: {planned}\n\nEinträge:\n" +
        string.Join("\n", items.Select(i => $"- [{i.Category}] {i.Title}: {i.Text}")));

    // ---------- gemeinsam ----------

    private static string Str(JsonElement e, string p) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>Erstes JSON-Objekt in der Antwort, auch wenn das Modell Text oder ```json drumherum schreibt.</summary>
    private static JsonElement? Json(string answer)
    {
        var a = answer.IndexOf('{'); var b = answer.LastIndexOf('}');
        if (a < 0 || b <= a) return null;
        try { return JsonDocument.Parse(answer[a..(b + 1)]).RootElement.Clone(); }
        catch (JsonException) { return null; }
    }

    public static string CutField(string? s) => Cut(s, MaxField);
}
