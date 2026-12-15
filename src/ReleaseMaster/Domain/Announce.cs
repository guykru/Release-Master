using System.Globalization;
using System.Text;
using ReleaseMaster.Api;

namespace ReleaseMaster.Domain;

/// <summary>Eine verschickte Vorankündigung: Art, Termin, für den sie galt, und wie viele Tage vorher sie ging.</summary>
public sealed record SentAnnouncement(string Kind, string Planned, int Lead, string Ts, int Sent);

/// <summary>
/// Automatische Vorankündigung an die Empfänger eines Release: 7 und 1 Tag vor der Einführung, und eine Korrektur, wenn sich
/// der Termin nach einer Ankündigung ändert. Der Text entsteht aus Daten, die schon da sind.
/// </summary>
public static class Announce
{
    public static readonly int[] Choices = [7, 1];
    public const string Correction = "Korrektur";
    // Die App läuft im invarianten Globalisierungsmodus: Wochentage darum selbst benennen.
    private static readonly string[] Weekdays = ["Sonntag", "Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag"];

    public static int[] ParseDays(string s) => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(x => int.TryParse(x, out var d) ? d : 0).Where(Choices.Contains).Distinct().OrderByDescending(d => d).ToArray();

    public static string JoinDays(IEnumerable<int> days) => string.Join(',', days.Where(Choices.Contains).Distinct().OrderByDescending(d => d));

    /// <summary>
    /// Welche Ankündigung heute fällig ist, oder null. Jede gilt für einen Termin; eine Ankündigung mit kleinerem oder gleichem
    /// Abstand deckt die grösseren ab, damit niemand zweimal am selben Tag Post bekommt.
    /// </summary>
    public static (string Kind, int Lead)? Due(DateOnly today, string planned, int[] days, IReadOnlyCollection<SentAnnouncement> sent)
    {
        if (!DateOnly.TryParseExact(planned, "yyyy-MM-dd", out var day) || today >= day) return null;
        var lead = day.DayNumber - today.DayNumber;
        var forThis = sent.Where(s => s.Planned == planned).ToList();
        // Termin geändert, nachdem schon angekündigt war: Korrektur, auch wenn die Vorankündigung inzwischen ausgeschaltet ist.
        // Massgebend ist die zuletzt verschickte Ankündigung (Reihenfolge wie verschickt): Wurde der Termin verschoben und
        // wieder zurückgesetzt, haben die Empfänger zuletzt das andere Datum gelesen.
        if (sent.Count > 0 && sent.Last().Planned != planned) return (Correction, lead);
        var due = days.Where(d => lead <= d).ToArray();
        if (due.Length == 0) return null;
        var closest = due.Min();
        if (forThis.Any(s => s.Lead <= closest)) return null;
        return ("T-" + closest, lead);
    }

    public sealed record Mail(string Subject, string Body);

    /// <summary>Was ausfällt: betroffene Systeme der Einträge mit Unterbrechung, und die längste erwartete Dauer.</summary>
    public static string Unavailable(IEnumerable<Entry> entries)
    {
        var down = entries.Where(e => e.Downtime is { Length: > 0 } d && d != Risk.Downtimes[0]).ToList();
        if (down.Count == 0) return "Keine Unterbrechung erwartet";
        var systems = down.SelectMany(e => e.Impact.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var longest = down.Select(e => e.Downtime).OrderByDescending(d => Array.IndexOf(Risk.Downtimes, d)).First();
        return (systems.Count > 0 ? string.Join(", ", systems) + ", " : "Unterbrechung ") + char.ToLowerInvariant(longest[0]) + longest[1..];
    }

    public static string When(string planned, string from, string to)
    {
        if (!DateOnly.TryParseExact(planned, "yyyy-MM-dd", out var day)) return "Termin offen";
        var d = Weekdays[(int)day.DayOfWeek] + ", " + day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        return from.Length > 0 && to.Length > 0 ? $"{d}, {from} bis {to}" : from.Length > 0 ? $"{d}, ab {from}" : d;
    }

    /// <param name="lead">Tage bis zur Einführung am Versandtag. Eine nachgeholte Wochenankündigung nennt damit den echten Abstand.</param>
    public static Mail Text(string kind, ReleaseRow r, string from, string to, string audience, string person, IReadOnlyList<Entry> entries, int? lead = null)
    {
        var day = DateOnly.TryParseExact(r.Planned, "yyyy-MM-dd", out var d) ? d.ToString("dd.MM.", CultureInfo.InvariantCulture) : "";
        var subject = kind == Correction ? $"Neuer Termin: {r.Name} am {day}"
            : audience == "it" ? $"Wartungsfenster {r.Name} am {day}" : $"{r.Name}: Einführung am {day}";
        var intro = kind switch
        {
            Correction => $"der Termin für «{r.Name}» hat sich geändert. Bitte beachten Sie den neuen Termin.",
            _ when lead == 1 => $"morgen führen wir «{r.Name}» ein.",
            _ when lead is > 1 and not 7 => $"in {lead} Tagen führen wir «{r.Name}» ein.",
            "T-1" => $"morgen führen wir «{r.Name}» ein.",
            "T-7" => $"in einer Woche führen wir «{r.Name}» ein.",
            _ => $"wir führen bald «{r.Name}» ein.",
        };
        IEnumerable<Entry> list = entries;
        if (audience == "mgmt") list = list.Where(Gates.InManagementView);
        var changes = list.Select(e => "- " + (e.Title.Length > 0 ? e.Title : "ohne Titel")).Take(12).ToList();
        var b = new StringBuilder();
        b.Append($"Guten Tag {person}\n\n{char.ToUpper(intro[0])}{intro[1..]}\n\n");
        b.Append($"Wann: {When(r.Planned, from, to)}\n");
        b.Append($"Nicht verfügbar: {Unavailable(entries)}\n");
        if (changes.Count > 0) b.Append("\nWas sich ändert:\n").Append(string.Join('\n', changes)).Append('\n');
        b.Append("\nNach der Einführung erhalten Sie die Release-Info mit allen Einzelheiten.\n");
        return new Mail(subject, b.ToString());
    }
}
