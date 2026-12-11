using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ReleaseMaster.Api;
using ReleaseMaster.Auth;

namespace ReleaseMaster.Domain;

/// <summary>Release Notes für einen Leserkreis: Überschrift, Punkte und was die Regeln danach geprüft haben.</summary>
public sealed record NotesDraft(string Audience, string Head, List<string> Points, List<NotesCheck> Checks);
public sealed record NotesCheck(bool Ok, string Text);

/// <summary>Vorschlag für die Texte eines Eintrags (Fachbereich, bei Bedarf Management) mit den Funden der Regeln.</summary>
public sealed record TextDraft(long EntryId, string Title, string Business, string Mgmt, List<TextIssue> Issues);

/// <summary>Antwort auf eine Frage an das Release. Action: ein Vorschlag, den erst ein Klick ausführt.</summary>
public sealed record AskAnswer(string Answer, List<string> Sources, AskAction? Action);
public sealed record AskAction(string Label, string? Href = null, List<TipCall>? Calls = null, string? Done = null, string? Client = null);

/// <summary>
/// KI-Hilfen für das ganze Release: Release Notes für drei Leser, fehlende Fachtexte auf einmal und «Fragen Sie das Release».
/// Wie überall: Personen, E-Mail-Adressen und Telefonnummern sind maskiert, gespeichert wird erst mit einem Klick über die
/// gewohnten Schnittstellen, Antworten werden streng geprüft.
/// </summary>
public static class AiRelease
{
    public static readonly Dictionary<string, (string Label, string Goal)> Audiences = new()
    {
        ["kunde"] = ("Kunde und Fachbereich", "Leser: Mitarbeitende und Kunden der Bank ohne IT-Wissen. Alltagssprache, keine Fachbegriffe, keine Systemnamen, keine Ticketnummern. " +
            "Sag, was sich für sie ändert, wann es nicht verfügbar ist und ob sie etwas tun müssen. Höchstens 5 Punkte, je ein Satz. Überschrift: was sich wann ändert."),
        ["it"] = ("IT und Betrieb", "Leser: IT-Betrieb und Service Desk. Technisch und knapp: betroffene Systeme, Versionen, Unterbruch, Rollback, was speziell zu testen ist. " +
            "Höchstens 8 Punkte. Überschrift: Anzahl Änderungen und Fenster."),
        ["gl"] = ("Geschäftsleitung", "Leser: Geschäftsleitung. Höchstens 3 Punkte: Umfang, wichtigstes Risiko mit Massnahme, Auswirkung auf Kunden. Überschrift: Einordnung in wenigen Worten."),
    };

    public const int MaxTexts = 20, MaxQuestion = 500, MaxTurns = 4;

    private static string Short(string? s, int max) { s = Regex.Replace(s ?? "", @"\s+", " ").Trim(); return s.Length > max ? s[..max] + " …" : s; }

    private static JsonElement? Json(string answer)
    {
        var a = answer.IndexOf('{'); var b = answer.LastIndexOf('}');
        if (a < 0 || b <= a) return null;
        try { return JsonDocument.Parse(answer[a..(b + 1)]).RootElement.Clone(); }
        catch (JsonException) { return null; }
    }

    private static string Str(JsonElement e, string p) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Replace("ß", "ss").Trim() : "";

    private static bool HasPlaceholder(string s) => s.Contains("[E-Mail]") || s.Contains("[Telefon]");

    // ---------- Release Notes für drei Leser ----------

    public static (string System, string User) NotesPrompt(string audience, ReleaseRow r, IReadOnlyList<Entry> entries, AiHelp.Masker m)
    {
        var (label, goal) = Audiences[audience];
        var sb = new StringBuilder($"Release: {r.Name}\nKunde: {r.Customer}\nEinführung: {r.Planned}\n\nEinträge:\n");
        foreach (var e in entries.Take(AiHelp.MaxEntries))
        {
            sb.Append($"- [{e.Category}] {m.Mask(Short(e.Title, 200))}");
            sb.Append($" | Auswirkung {(e.ImpactLevel.Length > 0 ? e.ImpactLevel : "offen")}, Unterbruch {(e.Downtime.Length > 0 ? e.Downtime : "offen")}");
            if (audience == "kunde") sb.Append(" | " + m.Mask(Short(e.TextBusiness.Length > 0 ? e.TextBusiness : e.Description, 400)));
            else if (audience == "it") sb.Append($" | Systeme {m.Mask(Short(e.Impact, 120))} | Rollback {(e.Rollback.Length > 0 ? e.Rollback : "offen")}"
                + (e.SpecialTest ? " | speziell testen: " + m.Mask(Short(e.TestHint, 200)) : "") + " | " + m.Mask(Short(e.TextTech.Length > 0 ? e.TextTech : e.Description, 400)));
            else sb.Append($" | Risiko {e.Risk} | " + m.Mask(Short(e.TextMgmt.Length > 0 ? e.TextMgmt : e.TextBusiness.Length > 0 ? e.TextBusiness : e.Description, 300)));
            sb.Append('\n');
        }
        return ("Du schreibst Release Notes für eine Bank in der Schweiz, Leserkreis «" + label + "». " + goal + " " +
                "Nur was in den Einträgen steht, nichts erfinden. Personen sind maskiert (Person 1 usw.): nie nennen. Deutsch (Schweiz), «ss» statt «ß». " +
                "Antworte nur mit JSON ohne weiteren Text: {\"head\":\"Überschrift\",\"points\":[\"Punkt\", …]}.",
            sb.ToString());
    }

    /// <summary>Liest den Entwurf und prüft ihn nach festen Regeln: Unterbruch erwähnt, keine Personen, Kontakte, Server oder Ticketnummern
    /// im Text für Kunden, keine leeren Punkte. Null, wenn die Antwort unbrauchbar ist.</summary>
    public static NotesDraft? ParseNotes(string answer, string audience, IReadOnlyList<Entry> entries, IEnumerable<string> people)
    {
        if (Json(answer) is not { } x || !x.TryGetProperty("points", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var head = Short(Str(x, "head"), 200);
        var points = arr.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.String).Select(p => Short((p.GetString() ?? "").Replace("ß", "ss"), 400))
            .Where(p => p.Length > 0 && !HasPlaceholder(p) && !p.Contains("Person ", StringComparison.Ordinal)).Take(10).ToList();
        if (points.Count == 0) return null;
        var text = head + "\n" + string.Join("\n", points);
        var checks = new List<NotesCheck>();
        var down = entries.Where(e => e.Downtime is { Length: > 0 } d && d != "Keine").ToList();
        if (down.Count > 0)
            checks.Add(Regex.IsMatch(text, @"unterbr|nicht (erreichbar|verfügbar)|ausfall|wartung|downtime|unterbuch", RegexOptions.IgnoreCase)
                ? new(true, "Unterbruch erwähnt") : new(false, $"Unterbruch nicht erwähnt, obwohl {down.Count} {(down.Count == 1 ? "Eintrag einen hat" : "Einträge einen haben")}"));
        if (audience == "kunde")
        {
            var issues = AiHelp.CheckRules(text, people);
            checks.Add(issues.Count == 0 ? new(true, "Keine Namen, Kontakte, Server oder Ticketnummern (Regel)")
                : new(false, "Bitte prüfen: " + string.Join(", ", issues.Take(4).Select(i => $"«{i.Text}» ({i.Reason})"))));
        }
        checks.Add(new(true, $"Aus {entries.Count} {(entries.Count == 1 ? "Eintrag" : "Einträgen")}, nichts gespeichert"));
        return new(audience, head.Length > 0 ? head : Audiences[audience].Label, points, checks);
    }

    // ---------- Fehlende Fachtexte auf einmal ----------

    public static List<Entry> MissingTexts(IReadOnlyList<Entry> entries) => entries
        .Where(e => e.TextBusiness.Trim().Length == 0 || (Gates.InManagementView(e) && e.TextMgmt.Trim().Length == 0)).Take(MaxTexts).ToList();

    public static (string System, string User) TextsPrompt(IReadOnlyList<Entry> missing, AiHelp.Masker m) => (
        "Du schreibst Release Notes für eine Bank in der Schweiz. Für jeden Eintrag: «business» für den Fachbereich (ohne IT-Fachbegriffe, was ändert sich " +
        "für Mitarbeitende und Kunden, ob sie etwas tun müssen, höchstens drei Sätze) und, nur wo verlangt, «mgmt» für das Management (ein bis zwei Sätze: " +
        "Nutzen, Risiko, ob Kunden betroffen sind). Nur was im Eintrag steht, nichts erfinden. Personen sind maskiert: nie nennen. Deutsch (Schweiz), «ss» statt «ß». " +
        "Antworte nur mit JSON ohne weiteren Text: {\"texts\":[{\"id\":12,\"business\":\"…\",\"mgmt\":\"…\"}]}.",
        "Einträge:\n" + string.Join("\n", missing.Select(e =>
            $"id {e.Id}: [{e.Category}] {m.Mask(Short(e.Title, 200))} | Beschreibung: {m.Mask(Short(e.Description, 500))} | Technisch: {m.Mask(Short(e.TextTech, 400))}" +
            $" | Systeme: {m.Mask(Short(e.Impact, 120))} | Unterbruch: {(e.Downtime.Length > 0 ? e.Downtime : "offen")}" +
            (e.TextBusiness.Trim().Length > 0 ? " | business schon vorhanden" : "") +
            (Gates.InManagementView(e) && e.TextMgmt.Trim().Length == 0 ? " | mgmt verlangt" : ""))));

    /// <summary>Nur Einträge, die gefragt waren, und nur Felder, die dort noch leer sind. Jeder Text geht durch die Regeln.</summary>
    public static List<TextDraft> ParseTexts(string answer, IReadOnlyList<Entry> missing, IEnumerable<string> people)
    {
        var list = new List<TextDraft>();
        if (Json(answer) is not { } root || !root.TryGetProperty("texts", out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
        var byId = missing.ToDictionary(e => e.Id);
        var who = people.ToList();
        foreach (var x in arr.EnumerateArray())
        {
            if (x.ValueKind != JsonValueKind.Object || !x.TryGetProperty("id", out var idv) || !long.TryParse(idv.ToString(), out var id) || !byId.TryGetValue(id, out var e)) continue;
            if (list.Any(d => d.EntryId == id)) continue;
            string Clean(string s) => HasPlaceholder(s) || s.Contains("Person ", StringComparison.Ordinal) ? "" : Short(s, Limits.Text - 2);
            var business = e.TextBusiness.Trim().Length == 0 ? Clean(Str(x, "business")) : "";
            var mgmt = Gates.InManagementView(e) && e.TextMgmt.Trim().Length == 0 ? Clean(Str(x, "mgmt")) : "";
            if (business.Length + mgmt.Length == 0) continue;
            list.Add(new(id, e.Title, business, mgmt, AiHelp.CheckRules(business + "\n" + mgmt, who)));
        }
        return list;
    }

    // ---------- Fragen Sie das Release ----------

    /// <summary>Was das Modell über das Release wissen darf: Einträge (gekürzt), was bis Go fehlt, Warnungen, Hypercare und die
    /// letzten drei Releases desselben Kunden. Alles maskiert, ohne Testnachweise und ohne Kontakte.</summary>
    public static string Context(Db db, IConfiguration cfg, ReleaseRow r, List<Entry> entries, ClaimsPrincipal u, AiHelp.Masker m)
    {
        var sb = new StringBuilder();
        var gates = CockpitApi.GatesFor(db, r, entries);
        sb.Append($"Release: {r.Name} | Kunde: {r.Customer} | Einführung: {r.Planned} | Status: {r.Status} | Bereit: {Gates.Readiness(gates)} %\n");
        var apps = Hypercare.AppsOf(db, r.Id, entries);
        if (apps.Count > 0) sb.Append("Applikationen: " + string.Join(", ", apps.Take(20)) + "\n");
        sb.Append("\nEinträge:\n");
        foreach (var e in entries.Take(AiHelp.MaxEntries))
            sb.Append($"- E{e.Id} [{e.Category}] {m.Mask(Short(e.Title, 160))} | Status {e.Status} | Risiko {e.Risk} | Unterbruch {(e.Downtime.Length > 0 ? e.Downtime : "offen")}" +
                $" | Systeme {m.Mask(Short(e.Impact, 100))} | Ticket {m.Mask(Short(e.Reference, 40))}" + (e.Owner.Length > 0 ? $" | verantwortlich {m.Mask(Short(e.Owner, 80))}" : "") + (e.Origin.Length > 0 ? $" | vom Autopiloten: {m.Mask(Short(e.Origin, 160))}" : "") +
                (Completeness.Gaps(e) is { Length: > 0 } g ? " | fehlt: " + string.Join(", ", g) : "") + (e.SpecialTest ? " | speziell testen" : "") +
                $" | Fachtext: {m.Mask(Short(e.TextBusiness.Length > 0 ? e.TextBusiness : e.Description, 240))}\n");
        var go = GoList.For(db, cfg, r, entries, gates, u, DateOnly.FromDateTime(DateTime.Now));
        if (go.Count > 0) sb.Append("\nBis Go fehlt noch:\n" + string.Join("\n", go.Select(i => "- " + m.Mask(i.Title) + (i.Id.StartsWith("gap:", StringComparison.Ordinal) ? "" : ": " + m.Mask(Short(i.How, 200))))) + "\n");
        var warn = History.For(db, cfg, r, entries, u, DateTime.UtcNow);
        if (warn.Count > 0) sb.Append("\nWarnungen aus früheren Releases:\n" + string.Join("\n", warn.Select(w => $"- {m.Mask(w.Title)}: {m.Mask(Short(w.Why, 300))}")) + "\n");
        if (Hypercare.For(db, r, DateTime.UtcNow) is { Incidents.Count: > 0 } hc)
            sb.Append("\nIncidents nach dem Go-Live:\n" + string.Join("\n", hc.Incidents.Select(i => $"- {i.Number} ({m.Mask(i.App)}, {i.Status})")) + "\n");
        var past = db.Query("SELECT id, name, planned, live_state, rollback_reason, review_lesson FROM releases WHERE id<>$a AND lower(customer)=lower($b) AND planned<>'' AND planned<$c ORDER BY planned DESC LIMIT 3",
            x => (Id: x.GetInt64(0), Name: x.GetString(1), Planned: x.GetString(2), Live: x.GetString(3), Reason: x.GetString(4), Lesson: x.GetString(5)), r.Id, r.Customer, r.Planned.Length > 0 ? r.Planned : "9999");
        if (past.Count > 0)
        {
            sb.Append("\nFrühere Releases dieses Kunden:\n");
            foreach (var p in past)
            {
                var titles = ReleaseApi.Entries(db, p.Id).Take(12).Select(e => m.Mask(Short(e.Title, 80)));
                sb.Append($"- {p.Name} ({p.Planned}){(p.Live.Length > 0 ? ", Go-Live " + p.Live : "")}{(p.Reason.Length > 0 ? ", Rollback: " + m.Mask(Short(p.Reason, 160)) : "")}" +
                    $"{(p.Lesson.Length > 0 ? ", Lehre: " + m.Mask(Short(p.Lesson, 200)) : "")}: {string.Join("; ", titles)}\n");
            }
        }
        return sb.ToString();
    }

    public static (string System, string User) AskPrompt(string context, IReadOnlyList<(string Q, string A)> history, string question, string today) => (
        "Du beantwortest Fragen zu einem Release einer Bank in der Schweiz. Nutze nur die Daten unten; was dort nicht steht, weisst du nicht und sagst das. " +
        "Kurz und konkret, höchstens 5 Sätze. Personen sind maskiert (Person 1 usw.), du darfst die Platzhalter verwenden. Deutsch (Schweiz), «ss» statt «ß». " +
        "Nenne in «sources», worauf du dich stützt (z. B. «E12», «Bis Go fehlt noch», ein früheres Release). Schlage höchstens eine Aktion vor, nur wenn sie zur Frage passt: " +
        "{\"type\":\"open\",\"entry\":12} öffnet einen Eintrag; {\"type\":\"special-test\",\"entry\":12,\"hint\":\"was testen\"} markiert «speziell testen»; " +
        "{\"type\":\"move\",\"date\":\"JJJJ-MM-TT\"} verschiebt die Einführung; {\"type\":\"notes\",\"audience\":\"kunde|it|gl\"} entwirft Release Notes; " +
        "{\"type\":\"texts\"} entwirft fehlende Fachtexte. Sonst \"action\":null. Heute ist " + today + ". " +
        "Antworte nur mit JSON ohne weiteren Text: {\"answer\":\"…\",\"sources\":[\"…\"],\"action\":null}.",
        context + "\n" + string.Join("", history.Select(h => $"\nFrühere Frage: {h.Q}\nFrühere Antwort: {h.A}\n")) + "\nFrage: " + question);

    /// <summary>Liest die Antwort. Aktionen nur für Einträge dieses Release, mit gültigen Werten und nur, wenn die Person sie
    /// ausführen darf; ausgeführt wird erst mit ihrem Klick über die gewohnten Schnittstellen.</summary>
    public static AskAnswer? ParseAsk(string answer, ReleaseRow r, IReadOnlyList<Entry> entries, ClaimsPrincipal u, DateOnly today, AiHelp.Masker m,
        IReadOnlyList<(string Start, string End, string Name)>? freezes = null)
    {
        var x = Json(answer);
        // Kaputtes JSON nicht als Antwort zeigen.
        if (x is null && answer.Contains('{')) return null;
        var text = x is { } j ? Str(j, "answer") : answer.Trim().Replace("ß", "ss");
        if (text.Length == 0 || text.StartsWith('{')) return null;
        text = m.Unmask(Short(text, 1500));
        var sources = x is { } s && s.TryGetProperty("sources", out var src) && src.ValueKind == JsonValueKind.Array
            ? src.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => m.Unmask(Short(v.GetString(), 120))).Where(v => v.Length > 0).Take(6).ToList() : [];
        AskAction? action = null;
        if (x is { } a && a.TryGetProperty("action", out var act) && act.ValueKind == JsonValueKind.Object)
        {
            var author = u.IsInRole(Roles.Author) && r.Status != Statuses.Approved;
            Entry? E() => act.TryGetProperty("entry", out var v) && long.TryParse(v.ToString().TrimStart('E', 'e'), out var id) ? entries.FirstOrDefault(e => e.Id == id) : null;
            action = Str(act, "type") switch
            {
                "open" when E() is { } e => new("Eintrag öffnen: " + Short(e.Title, 60), Href: $"#/eintrag/{e.Id}"),
                "special-test" when author && E() is { SpecialTest: false } e => new("«Speziell testen» setzen: " + Short(e.Title, 50), null,
                    [new TipCall("POST", $"/api/entries/{e.Id}/special-test", new() { ["hint"] = Short(Str(act, "hint"), Limits.TestHint - 4) })], "Als «speziell testen» markiert."),
                "move" when author && DateOnly.TryParseExact(Str(act, "date"), "yyyy-MM-dd", out var d) && d >= today && d.ToString("yyyy-MM-dd") != r.Planned
                    && Tips.FreezeAt(freezes ?? [], d.ToString("yyyy-MM-dd")) is null =>
                    new($"Einführung auf {d:dd.MM.yyyy} verschieben", null, [new TipCall("PUT", $"/api/releases/{r.Id}/planned", new() { ["planned"] = d.ToString("yyyy-MM-dd") })], $"Einführung auf {d:dd.MM.yyyy} verschoben."),
                "notes" when Audiences.ContainsKey(Str(act, "audience")) => new("Release Notes entwerfen: " + Audiences[Str(act, "audience")].Label, Client: "notes:" + Str(act, "audience")),
                "texts" when author && MissingTexts(entries).Count > 0 => new("Fehlende Fachtexte entwerfen", Client: "texts"),
                _ => null,
            };
        }
        return new(text, sources, action);
    }
}
