using ReleaseMaster.Api;

namespace ReleaseMaster.Domain;

/// <summary>Eine Regel, die vor dem Go erfüllt sein muss. Inaktive Regeln zählen nicht.</summary>
public sealed record Gate(string Id, string Title, bool Active, bool Ok, string Detail);

/// <summary>Release-Gates: Sie entscheiden, ob ein Go möglich ist.</summary>
public static class Gates
{
    /// <summary>Gehört der Eintrag in die Management-Kurzfassung?</summary>
    public static bool InManagementView(Entry e) => e.Risk is "Mittel" or "Hoch" || e.Category == "Breaking Change";

    public static Gate[] Evaluate(ReleaseRow r, IReadOnlyList<Entry> entries, IReadOnlyList<(string Start, string End, string Name)> freezes)
    {
        var n = entries.Count;
        string Titles(IEnumerable<Entry> list) => string.Join(", ", list.Select(e => "«" + (e.Title.Length > 0 ? e.Title : "ohne Titel") + "»").Take(3));

        var incomplete = entries.Where(e => Completeness.Gaps(e).Length > 0).ToList();
        var complete = n == 0
            ? new Gate("complete", "Alle Einträge vollständig", true, false, "Das Release hat noch keine Einträge.")
            : new Gate("complete", "Alle Einträge vollständig", true, incomplete.Count == 0,
                incomplete.Count == 0 ? $"{n} von {n} vollständig" : $"{n - incomplete.Count} von {n} vollständig · fehlt bei {Titles(incomplete)}");

        var high = entries.Where(e => e.Risk == "Hoch").ToList();
        var untested = high.Where(e => e.Rollback != "Getestet").ToList();
        var rollback = new Gate("rollback", "Rollback getestet bei hohem Risiko", true, untested.Count == 0,
            high.Count == 0 ? "Kein Eintrag mit hohem Risiko"
            : untested.Count == 0 ? $"{high.Count} von {high.Count} getestet"
            : $"{high.Count - untested.Count} von {high.Count} getestet · offen: {Titles(untested)}");

        var open = entries.Where(e => e.Status != Statuses.Approved).ToList();
        var approved = new Gate("approved", "Vier-Augen-Freigabe aller Einträge", true, n > 0 && open.Count == 0,
            n == 0 ? "Noch keine Einträge" : open.Count == 0 ? "Alle Einträge freigegeben" : $"{open.Count} Einträge warten auf eine zweite Person");

        Gate freeze;
        if (!DateOnly.TryParseExact(r.Planned, "yyyy-MM-dd", out var day))
            freeze = new Gate("freeze", "Kein Konflikt mit Freeze-Fenster", true, false, "Einführungsdatum fehlt");
        else
        {
            var hit = freezes.FirstOrDefault(f => string.CompareOrdinal(f.Start, r.Planned) <= 0 && string.CompareOrdinal(r.Planned, f.End) <= 0);
            freeze = hit.Name is null
                ? new Gate("freeze", "Kein Konflikt mit Freeze-Fenster", true, true, $"Einführung {day:dd.MM.yyyy} liegt ausserhalb aller Freeze-Fenster")
                : new Gate("freeze", "Kein Konflikt mit Freeze-Fenster", true, false, $"Einführung {day:dd.MM.yyyy} liegt im Freeze «{hit.Name}»");
        }

        var heat = new Gate("heat", "Heat-Changes vom CAB genehmigt", false, false, "Folgt mit der Heat-Anbindung");

        var missing = entries.Where(e => string.IsNullOrWhiteSpace(e.TextBusiness) || (InManagementView(e) && string.IsNullOrWhiteSpace(e.TextMgmt))).ToList();
        var texts = new Gate("texts", "Texte für alle Zielgruppen", true, n > 0 && missing.Count == 0,
            n == 0 ? "Noch keine Einträge" : missing.Count == 0 ? "IT, Fachbereich und Management vollständig" : $"Fach- oder Management-Text fehlt bei {Titles(missing)}");

        return [complete, rollback, approved, freeze, heat, texts];
    }

    public static int Readiness(Gate[] gates)
    {
        var active = gates.Where(g => g.Active).ToArray();
        return active.Length == 0 ? 0 : (int)Math.Round(100.0 * active.Count(g => g.Ok) / active.Length);
    }
}

/// <summary>Wo ein Release im Ablauf steht. Wird aus den Daten abgeleitet, nicht gespeichert.</summary>
public static class Lifecycle
{
    public static readonly string[] Stages = ["Sammeln", "Prüfen", "Go/No-Go", "Go-Live", "Nachbetrachtung", "Archiviert"];

    /// <param name="liveDone">Der Einführungstag ist vorbei: jetzt zählt die Nachbetrachtung.</param>
    public static string Stage(int entries, bool allInReview, bool allApproved, bool sealedCurrent, bool liveDone, bool archived)
    {
        if (archived) return "Archiviert";
        if (sealedCurrent) return liveDone ? "Nachbetrachtung" : "Go-Live";
        if (entries > 0 && allApproved) return "Go/No-Go";
        if (entries > 0 && allInReview) return "Prüfen";
        return "Sammeln";
    }

    /// <summary>Der Einführungstag liegt vor heute.</summary>
    public static bool LiveDone(string planned, DateOnly today) =>
        DateOnly.TryParseExact(planned, "yyyy-MM-dd", out var d) && d < today;
}
