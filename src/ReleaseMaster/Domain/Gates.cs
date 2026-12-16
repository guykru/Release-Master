using ReleaseMaster.Api;

namespace ReleaseMaster.Domain;

/// <summary>Eine Regel, die vor dem Go erfüllt sein muss. Inaktive Regeln zählen nicht.</summary>
public sealed record Gate(string Id, string Title, bool Active, bool Ok, string Detail);

/// <summary>Release-Gates: Sie entscheiden, ob ein Go möglich ist.</summary>
public static class Gates
{
    /// <summary>Gehört der Eintrag in die Management-Kurzfassung?</summary>
    public static bool InManagementView(Entry e) => e.Risk is "Mittel" or "Hoch" || e.Category == "Breaking Change";

    public static Gate[] Evaluate(ReleaseRow r, IReadOnlyList<Entry> entries, IReadOnlyList<(string Start, string End, string Name)> freezes, HeatState? heatState = null)
    {
        var n = entries.Count;
        string Titles(IEnumerable<Entry> list) => string.Join(", ", list.Select(e => "«" + (e.Title.Length > 0 ? e.Title : "ohne Titel") + "»").Take(3));

        var incomplete = entries.Where(e => Completeness.Gaps(e).Length > 0).ToList();
        var complete = n == 0
            ? new Gate("complete", "Alle Einträge vollständig", true, false, "Das Release hat noch keine Einträge.")
            : new Gate("complete", "Alle Einträge vollständig", true, incomplete.Count == 0,
                incomplete.Count == 0 ? $"{n} von {n} vollständig" : $"{n - incomplete.Count} von {n} vollständig · fehlt bei {Titles(incomplete)}");

        // Vorschläge des Autopiloten: aktiv, sobald ein Eintrag aus dem Autopiloten stammt.
        var auto = entries.Where(e => e.Origin.Length > 0).ToList();
        var unconfirmed = auto.Where(e => e.Unconfirmed).ToList();
        var confirmed = new Gate("confirmed", ConfirmedTitle, auto.Count > 0, unconfirmed.Count == 0,
            auto.Count == 0 ? "Kein Eintrag vom Autopiloten"
            : unconfirmed.Count == 0 ? $"{auto.Count} von {auto.Count} Vorschlägen von einer Person bestätigt"
            : $"{auto.Count - unconfirmed.Count} von {auto.Count} bestätigt · offen: {Titles(unconfirmed)}");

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

        var heat = HeatGate(entries, heatState ?? HeatState.Off, AppClock.UtcNow);

        var missing = entries.Where(e => string.IsNullOrWhiteSpace(e.TextBusiness) || (InManagementView(e) && string.IsNullOrWhiteSpace(e.TextMgmt))).ToList();
        var texts = new Gate("texts", "Texte für alle Zielgruppen", true, n > 0 && missing.Count == 0,
            n == 0 ? "Noch keine Einträge" : missing.Count == 0 ? "IT, Fachbereich und Management vollständig" : $"Fach- oder Management-Text fehlt bei {Titles(missing)}");

        // Das Gate für den Autopiloten erscheint nur, wenn ein Eintrag von ihm stammt.
        return auto.Count > 0 ? [complete, confirmed, rollback, approved, freeze, heat, texts] : [complete, rollback, approved, freeze, heat, texts];
    }

    public const string HeatTitle = "Changes vom CAB genehmigt";
    public const string ConfirmedTitle = "Vorschläge des Autopiloten bestätigt";

    /// <summary>Jeder Eintrag braucht mindestens einen Heat-Change, und alle seine Changes müssen einen genehmigten Status haben.
    /// Inaktiv, solange weder ein Schlüssel hinterlegt noch ein Export importiert ist.</summary>
    public static Gate HeatGate(IReadOnlyList<Entry> all, HeatState h, DateTime now)
    {
        if (!h.Active) return new Gate("heat", HeatTitle, false, false, "Inaktiv: unter Einstellungen › Ticket-System die Anbindung einrichten oder einen Export importieren.");
        if (all.Count == 0) return new Gate("heat", HeatTitle, true, false, "Noch keine Einträge");
        // Einträge, die bewusst ohne CAB-Freigabe im Release sind, zählen als erledigt; der Text nennt sie immer.
        var exempt = all.Where(e => e.CabExempt).ToList();
        var entries = all.Where(e => !e.CabExempt).ToList();
        var ex = exempt.Count == 0 ? "" : $"{exempt.Count} {(exempt.Count == 1 ? "Ausnahme" : "Ausnahmen")} ohne CAB: "
            + string.Join(", ", exempt.Take(5).Select(e => (e.Reference.Length > 0 ? e.Reference : "«" + e.Title + "»") + " (" + e.CabException.Trim() + ")"))
            + (exempt.Count > 5 ? " …" : "");
        if (entries.Count == 0) return new Gate("heat", HeatTitle, true, true, ex);
        if (h.DataAt is null) return new Gate("heat", HeatTitle, true, false, "Noch kein erfolgreicher Abgleich mit dem Ticket-System.");
        if (now - h.DataAt.Value > HeatState.MaxAge)
            return new Gate("heat", HeatTitle, true, false, $"Stand aus dem Ticket-System ist älter als 24 Stunden ({AppClock.ToLocal(h.DataAt.Value):dd.MM.yyyy HH:mm}). Abgleich oder Export erneuern.");
        string T(Entry e) => "«" + (e.Title.Length > 0 ? e.Title : "ohne Titel") + "»";
        var noTicket = entries.Where(e => HeatSettings.Numbers(e.Reference).Length == 0).ToList();
        var unknown = entries.SelectMany(e => HeatSettings.Numbers(e.Reference)).Where(n => !h.Status.ContainsKey(n)).Distinct().ToList();
        var open = entries.SelectMany(e => HeatSettings.Numbers(e.Reference)).Where(n => h.Status.ContainsKey(n) && !h.IsApproved(n)).Distinct().ToList();
        var stale = entries.SelectMany(e => HeatSettings.Numbers(e.Reference)).Where(n => h.IsApproved(n) && h.IsStale(n, now)).Distinct().ToList();
        var problems = new List<string>();
        if (stale.Count > 0) problems.Add("Stand älter als 24 Stunden: " + string.Join(", ", stale.Take(5)));
        if (noTicket.Count > 0) problems.Add("ohne Ticketnummer: " + string.Join(", ", noTicket.Select(T).Take(3)));
        if (unknown.Count > 0) problems.Add("nicht im Ticket-System gefunden: " + string.Join(", ", unknown.Take(5)));
        if (open.Count > 0) problems.Add("nicht genehmigt: " + string.Join(", ", open.Take(5).Select(n => $"{n} ({h.Status[n]})")));
        var count = entries.SelectMany(e => HeatSettings.Numbers(e.Reference)).Distinct().Count();
        if (ex.Length > 0) problems.Add(ex);
        return problems.Count == (ex.Length > 0 ? 1 : 0)
            ? new Gate("heat", HeatTitle, true, true, $"{count} von {count} Changes genehmigt · " + (ex.Length > 0 ? ex + " · " : "") + $"Stand {AppClock.ToLocal(h.DataAt.Value):dd.MM. HH:mm}, Quelle {(h.Source == "Heat" ? "API" : h.Source)}")
            : new Gate("heat", HeatTitle, true, false, string.Join(" · ", problems));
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
