using System.Security.Claims;
using ReleaseMaster.Api;
using ReleaseMaster.Auth;

namespace ReleaseMaster.Domain;

/// <summary>Was ein Klick auf «Übernehmen» direkt erledigt, und wie es sich rückgängig machen lässt. Die Oberfläche ruft
/// dafür die gewohnten Schnittstellen auf; ihre Rechte und ihr Audit gelten unverändert.</summary>
public sealed record TipCall(string Method, string Url, Dictionary<string, object?>? Body);
public sealed record TipFix(TipCall Do, TipCall? Undo, string Done);

/// <summary>
/// Ein Tipp des Assistenten. Erkannt wird er immer nach festen Regeln auf diesem Server, ohne Sprachmodell und ohne dass
/// Daten das Haus verlassen. Ai nennt die KI-Hilfe, die der Tipp anbietet («summary», «heat»): Sie läuft erst auf Klick.
/// </summary>
public sealed record Tip(string Id, string Kind, bool Important, string Where, string Title, string Body, string Action, string Href,
    long? ReleaseId = null, long? EntryId = null, TipFix? Fix = null, string? Ai = null);

/// <summary>Regeln für die Tipps. Nur Lesen; Tipps werden nicht gespeichert, nur was eine Person ausgeblendet hat.</summary>
public static class Tips
{
    /// <summary>Alle Tipp-Arten mit Namen für «Mein Konto» (dort lassen sich ausgeblendete wieder einschalten).</summary>
    public static readonly (string Kind, string Label)[] Kinds =
    [
        ("immer", "«Immer dabei» ohne Eintrag"), ("freeze", "Einführung im Freeze"), ("incident", "Offener Incident im Release"),
        ("fehlt", "Was vor dem Go noch fehlt"), ("pruefung", "Prüfung wartet"), ("vorankuendigung", "Vorankündigung nicht eingeschaltet"),
        ("doppelt", "Doppelt erfasst"), ("lehre", "Lehre aus einem früheren Release"), ("nachbetrachtung", "Nachbetrachtung fällig"),
        ("fachtext", "Fachtext fehlt"), ("hypercare", "Incidents nach dem Go-Live"), ("heat", "Heat-Changes ohne Release"), ("zusammenfassung", "Zusammenfassung für die Geschäftsleitung"),
    ];

    public const int Max = 30;
    public const int ReviewWaitDays = 2, SoonDays = 7, AnnounceDays = 10, ReviewDueDays = 3;

    /// <summary>Status eines Incidents, die als erledigt gelten (Teil des Worts genügt, Gross/klein egal).</summary>
    public static readonly string[] ClosedWords = ["resolved", "closed", "geschlossen", "gelöst", "erledigt", "cancel", "abgebrochen", "behoben"];

    public static bool IncidentOpen(string status) =>
        status.Length > 0 && !ClosedWords.Any(w => status.Contains(w, StringComparison.OrdinalIgnoreCase));

    private sealed record Rel(long Id, string Name, string Customer, string Status, string Planned, string Review, string Announce, string Lesson);

    /// <param name="ai">KI-Hilfen, die für diese Person bereitstehen (eingerichtet, eigener Schlüssel, vom Administrator erlaubt).</param>
    public static List<Tip> For(Db db, IConfiguration cfg, ClaimsPrincipal u, DateTime now, IReadOnlySet<string> ai)
    {
        var today = DateOnly.FromDateTime(now);
        bool Is(string role) => u.IsInRole(role);
        var author = Is(Roles.Author);
        var reviewer = Is(Roles.Reviewer) || Is(Roles.Approver);
        var worker = author || reviewer;
        if (!worker && !Is(Roles.Admin)) return [];
        var simple = Workflow.IsSimple(db);
        var login = u.Login();
        var display = u.Display();

        var releases = db.Query("SELECT id, name, customer, status, planned, review_result, announce, review_lesson FROM releases WHERE archived_at='' ORDER BY planned, id",
            r => new Rel(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7)));
        var allFreezes = db.Query("SELECT start_date, end_date, name, customer FROM freeze_windows ORDER BY start_date", r => (r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)));
        var maintenance = CalendarApi.MaintenanceDays(db, cfg);
        var written = db.Query("SELECT entry_id FROM authors WHERE user=$a", r => r.GetInt64(0), login).ToHashSet();
        var incidents = db.Query("SELECT number, status FROM heat_incidents", r => (r.GetString(0), r.GetString(1))).ToDictionary(x => x.Item1, x => x.Item2);
        var list = new List<Tip>();
        string T(Entry e) => "«" + (e.Title.Length > 0 ? e.Title : "ohne Titel") + "»";
        bool Mine(Entry e) => written.Contains(e.Id)
            || (e.Owner.Length > 0 && (e.Owner.Equals(display, StringComparison.OrdinalIgnoreCase) || e.Owner.Equals(login, StringComparison.OrdinalIgnoreCase)));

        foreach (var r in releases)
        {
            var entries = ReleaseApi.Entries(db, r.Id);
            var freezes = allFreezes.Where(f => f.Item4.Length == 0 || f.Item4.Equals(r.Customer, StringComparison.OrdinalIgnoreCase))
                .Select(f => (f.Item1, f.Item2, f.Item3)).ToList();
            var approved = r.Status == Statuses.Approved;
            var hasDay = DateOnly.TryParseExact(r.Planned, "yyyy-MM-dd", out var day);
            var daysLeft = hasDay ? day.DayNumber - today.DayNumber : int.MaxValue;
            var cockpit = "#/release/" + r.Id;
            var boardHref = simple ? cockpit : "#/board/" + r.Id;

            // 1 «Immer dabei»: Applikation gehört in jedes Release dieses Kunden, wird aber in keinem Eintrag erwähnt.
            if (author && !approved)
            {
                var recurring = db.Query("""
                    SELECT a.name FROM release_apps ra JOIN applications a ON a.id=ra.app_id
                    WHERE ra.release_id=$a AND a.recurring=1 AND a.status<>'Ausser Betrieb' ORDER BY a.name
                    """, x => x.GetString(0), r.Id);
                var text = string.Join("\n", entries.Select(e => e.Title + " " + e.Description + " " + e.Impact + " " + e.TextTech));
                var missing = recurring.Where(n => !text.Contains(n, StringComparison.OrdinalIgnoreCase)).ToList();
                if (missing.Count > 0)
                    list.Add(new($"immer:{r.Id}", "immer", false, "Release " + r.Name,
                        missing.Count == 1 ? $"{missing[0]} ist «immer dabei», hat aber keinen Eintrag" : $"{missing.Count} Applikationen «immer dabei» ohne Eintrag",
                        $"Bei {r.Customer} gehört {string.Join(", ", missing.Take(4))} in jedes Release. Kein Eintrag nennt sie bisher. Ein kurzer Eintrag «Keine Änderung» genügt.",
                        "Eintrag anlegen", boardHref, r.Id));
            }

            // 2 Freeze: Einführung liegt in einem Freeze-Fenster. Vorschlag: nächster freier Tag, auf Klick verschoben.
            if (hasDay && !approved && daysLeft >= 0 && FreezeAt(freezes, r.Planned) is { } freeze)
            {
                var next = NextFreeDay(day, freezes, maintenance);
                var fix = author && next is { } n
                    ? new TipFix(new("PUT", $"/api/releases/{r.Id}/planned", new() { ["planned"] = n.ToString("yyyy-MM-dd") }),
                        new("PUT", $"/api/releases/{r.Id}/planned", new() { ["planned"] = r.Planned }),
                        $"Einführung von «{r.Name}» auf {n:dd.MM.yyyy} verschoben.")
                    : null;
                list.Add(new($"freeze:{r.Id}:{r.Planned}", "freeze", true, "Kalender",
                    $"Einführung am {day:dd.MM.} liegt im Freeze «{freeze}»",
                    $"«{r.Name}» braucht so eine Ausnahme-Freigabe." + (next is { } nd ? $" Nächster freier Tag: {DayName(nd)}, {nd:dd.MM.yyyy}." : ""),
                    fix is null ? "Im Kalender ansehen" : $"Auf {next!.Value:dd.MM.} verschieben", "#/kalender/" + day.ToString("yyyy-MM"), r.Id, Fix: fix));
            }

            // 3 Offener Incident: ein Eintrag nennt einen Incident, der in Heat noch nicht erledigt ist.
            if (worker && !simple)
            {
                var open = entries.SelectMany(e => HeatSettings.IncidentNumbers(e.Reference).Select(n => (n, e)))
                    .Where(x => incidents.TryGetValue(x.n, out var s) && IncidentOpen(s)).ToList();
                if (open.Count > 0)
                {
                    var (n, e) = open[0];
                    list.Add(new($"incident:{r.Id}:{string.Join(",", open.Select(x => x.n).Distinct())}", "incident", true, "Go/No-Go",
                        open.Count == 1 ? $"Incident {n} ist noch offen" : $"{open.Select(x => x.n).Distinct().Count()} Incidents sind noch offen",
                        $"{T(e)} in «{r.Name}» nennt Incident {n} (Status «{incidents[n]}»). Vor dem Go klären, ob er gelöst ist.",
                        "Im Cockpit ansehen", cockpit, r.Id, e.Id));
                }
            }

            // 4 Vor dem Go fehlt noch etwas, und die Einführung ist bald.
            if (worker && !simple && !approved && entries.Count > 0 && daysLeft is >= 0 and <= SoonDays)
            {
                var gaps = entries.Where(e => Completeness.Gaps(e).Length > 0 || string.IsNullOrWhiteSpace(e.TextBusiness)
                    || (Gates.InManagementView(e) && string.IsNullOrWhiteSpace(e.TextMgmt))).ToList();
                var waiting = entries.Count(e => e.Status != Statuses.Approved);
                if (gaps.Count > 0 || waiting > 0)
                    list.Add(new($"fehlt:{r.Id}:{gaps.Count}:{waiting}", "fehlt", daysLeft <= 2, "Freigabe",
                        $"«{r.Name}» geht {(daysLeft == 0 ? "heute" : daysLeft == 1 ? "morgen" : $"in {daysLeft} Tagen")} live, es fehlt noch etwas",
                        string.Join(" ", new[]
                        {
                            gaps.Count > 0 ? $"{gaps.Count} {(gaps.Count == 1 ? "Eintrag ist" : "Einträge sind")} unvollständig, z. B. {T(gaps[0])}." : null,
                            waiting > 0 ? $"{waiting} {(waiting == 1 ? "Eintrag wartet" : "Einträge warten")} auf die Freigabe." : null,
                        }.Where(x => x is not null)),
                        gaps.Count > 0 ? "Zum ersten offenen Eintrag" : "Im Cockpit ansehen", gaps.Count > 0 ? "#/eintrag/" + gaps[0].Id : cockpit, r.Id, gaps.FirstOrDefault()?.Id));
            }

            // 5 Prüfung wartet zu lange.
            if (!simple && !approved)
            {
                var inReview = entries.Where(e => e.Status == Statuses.Review).ToList();
                var since = inReview.Count == 0 ? [] : db.Query("SELECT entry_id, MAX(ts) FROM entry_history WHERE release_id=$a GROUP BY entry_id",
                    x => (x.GetInt64(0), x.GetString(1)), r.Id).ToDictionary(x => x.Item1, x => x.Item2);
                var old = inReview.Where(e => since.TryGetValue(e.Id, out var ts) && DateTime.TryParse(ts, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t)
                    && (now.ToUniversalTime() - t.ToUniversalTime()).TotalDays >= ReviewWaitDays).ToList();
                var forMe = reviewer ? old.Where(e => !written.Contains(e.Id)).ToList() : [];
                var mineWaiting = author ? old.Where(Mine).ToList() : [];
                if (forMe.Count > 0)
                    list.Add(new($"pruefung:{r.Id}:{forMe.Count}", "pruefung", false, "Prüfung",
                        $"{forMe.Count} {(forMe.Count == 1 ? "Eintrag wartet" : "Einträge warten")} seit über {ReviewWaitDays} Tagen auf Ihre Prüfung",
                        $"In «{r.Name}», z. B. {T(forMe[0])}.", "Jetzt prüfen", "#/eintrag/" + forMe[0].Id, r.Id, forMe[0].Id));
                else if (mineWaiting.Count > 0)
                    list.Add(new($"pruefung:{r.Id}:{mineWaiting.Count}", "pruefung", false, "Prüfung",
                        $"{mineWaiting.Count} {(mineWaiting.Count == 1 ? "Ihr Eintrag wartet" : "Ihrer Einträge warten")} seit über {ReviewWaitDays} Tagen auf Prüfung",
                        $"In «{r.Name}», z. B. {T(mineWaiting[0])}. Vielleicht kurz bei den Prüfenden nachfragen.", "Eintrag öffnen", "#/eintrag/" + mineWaiting[0].Id, r.Id, mineWaiting[0].Id));
            }

            // 6 Vorankündigung ist nicht eingeschaltet, obwohl die Einführung bald ist.
            if (worker && !simple && hasDay && daysLeft is > 0 and <= AnnounceDays && r.Announce.Length == 0)
            {
                var sent = db.Query("SELECT COUNT(*) FROM announcements WHERE release_id=$a", x => x.GetInt64(0), r.Id).Single();
                if (sent == 0)
                    list.Add(new($"vorankuendigung:{r.Id}", "vorankuendigung", false, "Verteilen",
                        $"Kunden von «{r.Name}» wissen noch nichts",
                        $"Einführung in {daysLeft} Tagen. Die Vorankündigung ist nicht eingeschaltet. Sie verschickt die Mitteilung 7 und 1 Tag vorher von selbst.",
                        "Vorankündigung einrichten", "#/golive/" + r.Id, r.Id));
            }

            // 7 Doppelt erfasst: gleiches Heat-Ticket oder gleicher Titel im selben Release.
            if (author && !approved && entries.Count > 1)
            {
                var dupe = Duplicates(entries);
                if (dupe is { } d)
                    list.Add(new($"doppelt:{r.Id}:{d.A.Id}:{d.B.Id}", "doppelt", false, "Eintrag",
                        "Vielleicht doppelt erfasst", $"{T(d.A)} und {T(d.B)} in «{r.Name}» {d.Why}.", "Beide ansehen", boardHref, r.Id, d.A.Id));
            }

            // 8 Lehre aus einem früheren Release mit denselben Applikationen.
            if (author && !simple && !approved)
            {
                var lesson = db.Query("""
                    SELECT p.name, p.review_lesson FROM releases p
                    WHERE p.id<>$a AND p.review_lesson<>'' AND EXISTS(
                      SELECT 1 FROM release_apps x JOIN release_apps y ON y.app_id=x.app_id WHERE x.release_id=p.id AND y.release_id=$a)
                    ORDER BY p.review_at DESC LIMIT 1
                    """, x => (Name: x.GetString(0), Lesson: x.GetString(1)), r.Id).FirstOrDefault();
                if (lesson.Name is not null)
                    list.Add(new($"lehre:{r.Id}:{lesson.Name}", "lehre", false, "Neues Release",
                        $"Lehre aus «{lesson.Name}»", Cut(lesson.Lesson, 280), "Release öffnen", cockpit, r.Id));
            }

            // 9 Nachbetrachtung fällig: Einführung ist ein paar Tage her.
            if (!simple && approved && r.Review.Length == 0 && hasDay && today.DayNumber - day.DayNumber >= ReviewDueDays && (author || Is(Roles.Approver)))
                list.Add(new($"nachbetrachtung:{r.Id}", "nachbetrachtung", false, "Nach Go-Live",
                    $"Nachbetrachtung für «{r.Name}» ist fällig", $"Die Einführung war vor {today.DayNumber - day.DayNumber} Tagen. Drei kurze Fragen, danach lässt es sich archivieren.",
                    "Drei Fragen beantworten", cockpit, r.Id));

            // Hypercare: neue Incidents zur gleichen Applikation kurz nach dem Go-Live. Ab zwei offenen: Rollback prüfen.
            if (worker && !simple && approved && ReleaseApi.Get(db, r.Id) is { } row
                && Hypercare.For(db, row, now.ToUniversalTime()) is { Active: true, Incidents.Count: > 0 } hc)
                list.Add(new($"hypercare:{r.Id}:{hc.Incidents.Count}", "hypercare", hc.SuggestRollback, "Nach Go-Live",
                    hc.SuggestRollback ? $"{hc.Incidents.Count(i => i.Open)} offene Incidents nach dem Go-Live von «{r.Name}»: Rollback prüfen?"
                        : $"Incident {hc.Incidents[^1].Number} nach dem Go-Live von «{r.Name}»",
                    string.Join(" · ", hc.Incidents.TakeLast(3).Select(i => $"{i.Number} ({i.App}): {Cut(i.Subject, 60)}")),
                    hc.SuggestRollback ? "Zum Go-Live-Ablauf" : "Im Cockpit ansehen", hc.SuggestRollback ? "#/golive/" + r.Id : cockpit, r.Id));

            // Fachtext fehlt: Regel erkennt, im Eintrag hilft die KI auf Klick beim Formulieren.
            if (author && !approved)
            {
                var noText = entries.Where(e => Mine(e) && string.IsNullOrWhiteSpace(e.TextBusiness)
                    && (e.TextTech.Trim().Length > 0 || e.Description.Trim().Length > 0)).ToList();
                if (noText.Count > 0)
                    list.Add(new($"fachtext:{r.Id}:{noText.Count}", "fachtext", false, "Eintrag",
                        noText.Count == 1 ? $"{T(noText[0])} hat noch keinen Fachtext" : $"{noText.Count} Ihrer Einträge haben noch keinen Fachtext",
                        ai.Contains(AiHelp.Text) ? "Der Assistent kann ihn im Eintrag aus dem technischen Text vorschlagen. Sie prüfen und übernehmen."
                            : "Ohne Fachtext gilt im PDF die Beschreibung. Für die Bank ist ein eigener, verständlicher Text besser.",
                        "Eintrag öffnen", "#/eintrag/" + noText[0].Id, r.Id, noText[0].Id));
            }

            // Zusammenfassung für die Geschäftsleitung: alle Einträge freigegeben, die KI schreibt auf Klick drei Sätze.
            if (ai.Contains(AiHelp.Summary) && (author || Is(Roles.Approver)) && entries.Count > 1 && entries.All(e => e.Status == Statuses.Approved) && !approved)
                list.Add(new($"zusammenfassung:{r.Id}:{entries.Count}", "zusammenfassung", false, "Veröffentlichen",
                    "Zusammenfassung für die Geschäftsleitung", $"Alle {entries.Count} Einträge von «{r.Name}» sind freigegeben. Soll der Assistent drei Sätze für das Deckblatt vorschlagen?",
                    "Mit KI schreiben", cockpit, r.Id, Ai: AiHelp.Summary));
        }

        // Heat-Changes ohne Release: einmal, für das nächste offene Release.
        if (author && !simple && releases.FirstOrDefault(r => r.Status != Statuses.Approved && string.CompareOrdinal(r.Planned, today.ToString("yyyy-MM-dd")) >= 0) is { } upcoming)
        {
            var used = db.Query("SELECT reference FROM entries WHERE reference<>''", x => x.GetString(0)).SelectMany(HeatSettings.Numbers).ToHashSet();
            var free = db.Query("SELECT number FROM heat_changes", x => x.GetString(0)).Count(n => !used.Contains(n));
            if (free > 0)
            {
                var withAi = ai.Contains(AiHelp.Heat);
                list.Add(new($"heat:{upcoming.Id}:{free}", "heat", false, "Heat",
                    $"{free} Heat-{(free == 1 ? "Change ist" : "Changes sind")} noch keinem Release zugeordnet",
                    withAi ? $"Der Assistent kann vorschlagen, welche davon zu «{upcoming.Name}» passen. Gesendet werden nur Nummer, Titel und Kurzbeschreibung."
                        : $"Vielleicht gehören welche zu «{upcoming.Name}». In der Heat-Liste lassen sie sich mit einem Klick anhängen.",
                    withAi ? "Mit KI vorschlagen" : "Heat-Liste öffnen", "#/heat", upcoming.Id, Ai: withAi ? AiHelp.Heat : null));
            }
        }
        return list.OrderByDescending(t => t.Important).Take(Max).ToList();
    }

    private static string Cut(string s, int max) => s.Length > max ? s[..max] + " …" : s;

    private static readonly string[] DayNames = ["Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag", "Sonntag"];
    public static string DayName(DateOnly d) => DayNames[((int)d.DayOfWeek + 6) % 7];

    public static string? FreezeAt(IReadOnlyList<(string Start, string End, string Name)> freezes, string iso) =>
        freezes.FirstOrDefault(f => string.CompareOrdinal(f.Start, iso) <= 0 && string.CompareOrdinal(iso, f.End) <= 0).Name;

    /// <summary>Erster Tag nach <paramref name="from"/> ausserhalb aller Freeze-Fenster: an einem Wartungstag, wenn welche
    /// eingestellt sind, sonst Montag bis Freitag. Null, wenn in 120 Tagen keiner passt.</summary>
    public static DateOnly? NextFreeDay(DateOnly from, IReadOnlyList<(string Start, string End, string Name)> freezes, IReadOnlyCollection<string> maintenance)
    {
        for (var d = from.AddDays(1); d <= from.AddDays(120); d = d.AddDays(1))
        {
            var wd = Conflicts.Short(d);
            var fits = maintenance.Count > 0 ? maintenance.Contains(wd) : d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);
            if (fits && FreezeAt(freezes, d.ToString("yyyy-MM-dd")) is null) return d;
        }
        return null;
    }

    /// <summary>Zwei Einträge mit demselben Heat-Ticket oder demselben Titel (Gross/klein und Leerzeichen egal).</summary>
    public static (Entry A, Entry B, string Why)? Duplicates(IReadOnlyList<Entry> entries)
    {
        var byTicket = entries.SelectMany(e => HeatSettings.Numbers(e.Reference).Concat(HeatSettings.IncidentNumbers(e.Reference).Select(n => "INC" + n)).Distinct().Select(n => (n, e)))
            .GroupBy(x => x.n).FirstOrDefault(g => g.Count() > 1);
        if (byTicket is not null)
        {
            var two = byTicket.Take(2).ToArray();
            var number = byTicket.Key.StartsWith("INC", StringComparison.Ordinal) ? "Incident " + byTicket.Key[3..] : "Change " + byTicket.Key;
            return (two[0].e, two[1].e, $"nennen beide {number}");
        }
        static string Norm(string s) => string.Join(' ', s.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var byTitle = entries.Where(e => e.Title.Trim().Length > 3).GroupBy(e => Norm(e.Title)).FirstOrDefault(g => g.Count() > 1);
        return byTitle is null ? null : (byTitle.First(), byTitle.Skip(1).First(), "haben denselben Titel");
    }
}

/// <summary>Was eine Person bei den Tipps eingestellt hat: an, nur wichtige oder aus, und welche Arten sie ausgeblendet hat.
/// Eigene Tabelle ausserhalb der Schemaversion; jede Person sieht und ändert nur ihre eigenen Einstellungen.</summary>
public static class TipPrefs
{
    public static readonly string[] Modes = ["an", "wichtig", "aus"];

    public static (string Mode, string[] Muted) Get(Db db, long userId)
    {
        var rows = db.Query("SELECT key, value FROM assistant_tip_prefs WHERE user_id=$a", r => (r.GetString(0), r.GetString(1)), userId);
        var mode = rows.FirstOrDefault(x => x.Item1 == "mode").Item2 is { } m && Modes.Contains(m) ? m : "an";
        return (mode, rows.Where(x => x.Item1.StartsWith("mute:", StringComparison.Ordinal) && x.Item2 == "1").Select(x => x.Item1[5..]).Order().ToArray());
    }

    public static void Set(Db.Tx tx, long userId, string key, string value) =>
        tx.Upsert("assistant_tip_prefs", ["user_id", "key"], ["user_id", "key", "value"],
            userId, key, value);
}
