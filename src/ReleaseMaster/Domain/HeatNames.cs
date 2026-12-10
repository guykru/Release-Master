using System.Text.RegularExpressions;

namespace ReleaseMaster.Domain;

/// <summary>Ein Heat-Ticket mit Betreff aus Heat und bestätigtem Kurznamen (leer, wenn keiner).</summary>
public sealed record HeatName(string Number, string Subject, string ShortTitle, string ShortBy, string ShortAt)
{
    /// <summary>Was die App anzeigt: der bestätigte Kurzname, sonst der Vorschlag der Regel.</summary>
    public string Display => ShortTitle.Length > 0 ? ShortTitle : HeatNames.Suggest(Subject);
}

/// <summary>
/// Kurznamen für Heat-Changes, -Incidents und -Problems. Heat-Betreffe sind oft lang und technisch («_ NetWrix Monitoring for
/// swl-pamdb001/002, … (Service Request 922320)»). Die Regel macht daraus einen ersten Vorschlag, eine Person bestätigt
/// oder schreibt ihn um. Der Betreff aus Heat bleibt unverändert gespeichert und steht im Anhang der vollständigen Fassung.
/// </summary>
public static class HeatNames
{
    public const int MaxLength = 120;

    private static readonly Regex Lead = new(@"^[\s_\-–—·.:*#>]+", RegexOptions.Compiled);
    private static readonly Regex Request = new(@"\s*[\(\[]\s*(?:service\s*request|request|sr|anfrage|ticket|req)\s*(?:nr\.?|no\.?|#|:)?\s*\d{3,}\s*[\)\]]", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    // Server wie «swl-pamdb001», auch mit Kurzform weiterer Nummern «swl-pamdb001/002».
    private const string HostPattern = @"\b[a-z]{2,6}-[a-z][a-z0-9-]*?\d{2,4}(?:/\d{2,4})*\b";
    private static readonly Regex Host = new(HostPattern, RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Hosts = new(HostPattern + @"(?:\s*(?:,|;|&|\+|\bund\b|\band\b)\s*" + HostPattern + @")*", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    // Am Ende angehängte Person, z. B. «… funktioniert nicht mehr - Miriam Tomas». Nur zwei oder drei Wörter mit Grossbuchstaben.
    private static readonly Regex Person = new(@"\s+[-–—]\s+\p{Lu}[\p{Ll}'’-]+(?:\s+\p{Lu}[\p{Ll}'’-]+){1,2}\s*$", RegexOptions.Compiled);
    private static readonly Regex Space = new(@"\s+", RegexOptions.Compiled);

    /// <summary>Vorschlag der Regel für einen Kurznamen. Ändert nur die Form, erfindet nichts dazu.</summary>
    public static string Suggest(string? subject)
    {
        var s = Space.Replace(subject ?? "", " ").Trim();
        if (s.Length == 0) return "";
        s = Lead.Replace(s, "");
        s = Request.Replace(s, "");
        s = Hosts.Replace(s, m =>
        {
            var n = Host.Matches(m.Value).Sum(h => h.Value.Count(c => c == '/') + 1);
            return n == 1 ? m.Value : $"{n} Server";
        });
        s = Person.Replace(s, "");
        s = Space.Replace(s, " ").Trim().TrimEnd(',', ';', '-', '–', ':').Trim();
        if (s.Length == 0) s = Space.Replace(subject ?? "", " ").Trim();
        if (s.Length > 0 && char.IsLower(s[0])) s = char.ToUpperInvariant(s[0]) + s[1..];
        return Cut(s, 90);
    }

    /// <summary>Kürzt an einer Wortgrenze und hängt «…» an.</summary>
    public static string Cut(string s, int max)
    {
        if (s.Length <= max) return s;
        var cut = s.LastIndexOf(' ', max - 1);
        return (cut > max / 2 ? s[..cut] : s[..(max - 1)]).TrimEnd(',', ';', '-', ' ') + "…";
    }

    /// <summary>Alle gespeicherten Tickets einer Art. kind: «changes», «incidents» oder «problems».</summary>
    public static Dictionary<string, HeatName> Load(Db db, string kind) =>
        db.Query($"SELECT number, subject, short_title, short_by, short_at FROM {Table(kind)}",
            r => new HeatName(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)))
            .ToDictionary(x => x.Number);

    public static string Table(string kind) => kind == "incidents" ? "heat_incidents" : kind == "problems" ? "heat_problems" : "heat_changes";

    /// <summary>Originaltitel aus Heat für einen Eintrag: nur wenn er aus Heat kommt und einen anderen Titel trägt.</summary>
    public static string? OriginalFor(Entry e, IReadOnlyDictionary<string, HeatName> changes, IReadOnlyDictionary<string, HeatName> incidents,
        IReadOnlyDictionary<string, HeatName>? problems = null)
    {
        var subjects = HeatSettings.Numbers(e.Reference).Select(n => changes.TryGetValue(n, out var c) ? c.Subject : null)
            .Concat(HeatSettings.IncidentNumbers(e.Reference).Select(n => incidents.TryGetValue(n, out var i) ? i.Subject : null))
            .Concat(HeatSettings.ProblemNumbers(e.Reference).Select(n => problems is not null && problems.TryGetValue(n, out var p) ? p.Subject : null))
            .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).Distinct().ToList();
        if (subjects.Count == 0 || subjects.Any(s => s == e.Title.Trim())) return null;
        return string.Join(" · ", subjects);
    }

    /// <summary>Ticketnummern eines Eintrags als «CHG 4711», «INC 12345».</summary>
    public static string Label(string reference)
    {
        var parts = HeatSettings.Numbers(reference).Select(n => "CHG " + n).Concat(HeatSettings.IncidentNumbers(reference).Select(n => "INC " + n))
            .Concat(HeatSettings.ProblemNumbers(reference).Select(n => "PRB " + n)).ToList();
        return string.Join(", ", parts);
    }
}
