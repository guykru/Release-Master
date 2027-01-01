using System.Globalization;
using System.Text.RegularExpressions;

namespace ReleaseMaster.Domain;

/// <summary>Ein Release mit Go, so wie die Kennzahlen es brauchen. Go = erste versiegelte Fassung.</summary>
public sealed record KpiRelease(long Id, string Name, string Customer, string Planned, DateOnly? Created, DateOnly Go,
    int Moves, int MoveDays, int Exceptions, string Result, bool Archived, bool LiveRollback = false)
{
    /// <summary>Zurückgerollt: laut Nachbetrachtung oder weil beim Go-Live ein Rollback ausgelöst wurde.</summary>
    public bool RolledBack => Result == Kpi.RolledBack || LiveRollback;

    /// <summary>Tage von «Release angelegt» bis zum Go; null, wenn die Anlage nicht im Audit-Trail steht.</summary>
    public int? LeadDays => Created is { } c ? Math.Max(0, Go.DayNumber - c.DayNumber) : null;
}

/// <summary>Die vier Zahlen eines Zeitraums.</summary>
public sealed record KpiNumbers(int Base, int Reviewed, int Success, int Problems, int RolledBack, int Punctual, int? MedianLead)
{
    public int? SuccessPct => Reviewed == 0 ? null : Pct(Success, Reviewed);
    public int? PunctualPct => Base == 0 ? null : Pct(Punctual, Base);
    private static int Pct(int n, int of) => (int)Math.Round(100.0 * n / of, MidpointRounding.AwayFromZero);
}

/// <summary>Zeitraum der Seite: von, bis (beide inklusive) und der Vergleichszeitraum davor.</summary>
public sealed record KpiPeriod(string Key, DateOnly From, DateOnly To, DateOnly PrevFrom, DateOnly PrevTo, string Compare);

/// <summary>
/// Kennzahlen über Releases (Optimierung 3): Erfolg laut Nachbetrachtung, Termintreue, Durchlaufzeit und Rollbacks.
/// Gerechnet nur aus Daten, die es schon gibt: Nachbetrachtung am Release, erste versiegelte Fassung (Go) und Audit-Trail
/// (Anlage, Verschiebung der Einführung, Vier-Augen-Ausnahmen). Es wird nichts zusätzlich erfasst oder gespeichert.
/// </summary>
public static class Kpi
{
    public const string Success = "Erfolgreich", Problems = "Mit Problemen", RolledBack = "Zurückgerollt";
    public static readonly string[] Periods = ["12m", "6m", "jahr"];

    public static KpiPeriod Period(string? key, DateOnly today)
    {
        switch (key)
        {
            case "6m":
            {
                var from = today.AddMonths(-6).AddDays(1);
                var len = today.DayNumber - from.DayNumber;
                return new("6m", from, today, from.AddDays(-len - 1), from.AddDays(-1), "gegenüber den 6 Monaten davor");
            }
            case "jahr":
            {
                var from = new DateOnly(today.Year, 1, 1);
                return new("jahr", from, today, from.AddYears(-1), today.AddYears(-1), "gegenüber dem Vorjahr bis heute");
            }
            default:
            {
                var from = today.AddMonths(-12).AddDays(1);
                return new("12m", from, today, from.AddMonths(-12), from.AddDays(-1), "gegenüber Vorjahr");
            }
        }
    }

    /// <summary>Zahlen über die Releases mit Go im Zeitraum. Verschoben zählt nur, was nach dem Go verschoben wurde.</summary>
    public static KpiNumbers Numbers(IReadOnlyCollection<KpiRelease> list)
    {
        var leads = list.Select(r => r.LeadDays).OfType<int>().ToList();
        return new(list.Count, list.Count(r => r.Result.Length > 0), list.Count(r => r.Result == Success), list.Count(r => r.Result == Problems),
            list.Count(r => r.RolledBack), list.Count(r => r.Moves == 0), Median(leads));
    }

    public static int? Median(List<int> values)
    {
        if (values.Count == 0) return null;
        var s = values.Order().ToList();
        var m = s.Count / 2;
        return s.Count % 2 == 1 ? s[m] : (int)Math.Round((s[m - 1] + s[m]) / 2.0, MidpointRounding.AwayFromZero);
    }

    public static List<KpiRelease> In(IEnumerable<KpiRelease> all, DateOnly from, DateOnly to, string customer) =>
        all.Where(r => r.Go >= from && r.Go <= to && (customer.Length == 0 || r.Customer == customer)).ToList();

    /// <summary>Median der Durchlaufzeit je Quartal (nach Go-Datum), die letzten sechs Quartale bis und mit dem von <paramref name="to"/>.</summary>
    public static List<(string Label, int? Median, int Count)> Quarters(IEnumerable<KpiRelease> all, DateOnly to, string customer)
    {
        var list = all.Where(r => customer.Length == 0 || r.Customer == customer).ToList();
        var q = (to.Year * 4) + (to.Month - 1) / 3;
        return Enumerable.Range(0, 6).Select(i => q - 5 + i).Select(n =>
        {
            int year = n / 4, quarter = n % 4 + 1;
            var hits = list.Where(r => r.Go.Year == year && (r.Go.Month - 1) / 3 + 1 == quarter).Select(r => r.LeadDays).OfType<int>().ToList();
            return ($"Q{quarter} {year % 100:00}", Median(hits), hits.Count);
        }).ToList();
    }

    private static readonly Regex ReleaseRef = new(@"^(?:Release )?#(\d+)\b", RegexOptions.CultureInvariant);
    private static readonly Regex EntryRef = new(@"^Eintrag #(\d+)\b", RegexOptions.CultureInvariant);
    private static readonly Regex Move = new(@"^Release #\d+: (\S+) → (\S+)$", RegexOptions.CultureInvariant);

    /// <summary>Liest alle noch vorhandenen Releases mit Go. Gelöschte Releases fehlen, archivierte sind dabei.</summary>
    public static List<KpiRelease> Load(Db db)
    {
        var go = new Dictionary<long, DateTime>();
        foreach (var (rid, ts) in db.Query("SELECT release_id, MIN(ts) FROM seals GROUP BY release_id", r => (r.GetInt64(0), r.GetString(1))))
            if (DateTime.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t)) go[rid] = t;
        if (go.Count == 0) return [];

        var created = new Dictionary<long, DateTime>();
        var moves = new Dictionary<long, (int Count, int Days)>();
        var exceptions = new Dictionary<long, int>();
        var rolledBack = new HashSet<long>();
        // Nur die Ereignisse, die zählen; die Namen sind feste Texte aus dem Code (keine Eingabe).
        var audit = db.Query("SELECT ts, action, detail FROM audit WHERE action IN ('Release erstellt', 'Release vom Rhythmus angelegt', 'Einführung verschoben', 'Vier-Augen-Ausnahme', 'Rollback ausgelöst') ORDER BY id",
            r => (r.GetString(0), r.GetString(1), r.GetString(2)));
        // Ausnahmen beim Freigeben eines Eintrags nennen den Eintrag («Eintrag #12: …»), die beim Go das Release.
        var entryRelease = new Dictionary<long, long>();
        foreach (var (eid, rid) in db.Query("SELECT entry_id, release_id FROM entry_history UNION SELECT id, release_id FROM entries", r => (r.GetInt64(0), r.GetInt64(1))))
            entryRelease[eid] = rid;
        foreach (var (ts, action, detail) in audit)
        {
            long rid;
            if (ReleaseRef.Match(detail) is { Success: true } m) rid = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            else if (action == "Vier-Augen-Ausnahme" && EntryRef.Match(detail) is { Success: true } em
                && entryRelease.TryGetValue(long.Parse(em.Groups[1].Value, CultureInfo.InvariantCulture), out var er)) rid = er;
            else continue;
            if (!go.TryGetValue(rid, out var goAt)) continue;
            if (!DateTime.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)) continue;
            switch (action)
            {
                case "Release erstellt":
                case "Release vom Rhythmus angelegt":
                    created.TryAdd(rid, at);
                    break;
                case "Einführung verschoben" when at > goAt:
                    var days = 0;
                    if (Move.Match(detail) is { Success: true } mv && DateOnly.TryParseExact(mv.Groups[1].Value, "yyyy-MM-dd", out var a)
                        && DateOnly.TryParseExact(mv.Groups[2].Value, "yyyy-MM-dd", out var b)) days = b.DayNumber - a.DayNumber;
                    var cur = moves.GetValueOrDefault(rid);
                    moves[rid] = (cur.Count + 1, cur.Days + days);
                    // Neuer Termin = neuer Anlauf: Ein Rollback davor zählt nicht mehr für diese Einführung.
                    rolledBack.Remove(rid);
                    break;
                case "Vier-Augen-Ausnahme":
                    exceptions[rid] = exceptions.GetValueOrDefault(rid) + 1;
                    break;
                case "Rollback ausgelöst":
                    rolledBack.Add(rid);
                    break;
            }
        }

        return db.Query("SELECT id, name, customer, planned, review_result, archived_at FROM releases ORDER BY id",
                r => (Id: r.GetInt64(0), Name: r.GetString(1), Customer: r.GetString(2), Planned: r.GetString(3), Result: r.GetString(4), Archived: r.GetString(5).Length > 0))
            .Where(r => go.ContainsKey(r.Id))
            .Select(r =>
            {
                var mv = moves.GetValueOrDefault(r.Id);
                return new KpiRelease(r.Id, r.Name, r.Customer, r.Planned, created.TryGetValue(r.Id, out var c) ? AppClock.DateOf(c) : null,
                    AppClock.DateOf(go[r.Id]), mv.Count, mv.Days, exceptions.GetValueOrDefault(r.Id), r.Result, r.Archived, rolledBack.Contains(r.Id));
            }).ToList();
    }

    // ---------- Darstellung, gleich für Seite und Export ----------
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-CH");

    public static string Day(string iso) => DateOnly.TryParseExact(iso, "yyyy-MM-dd", out var d) ? d.ToString("dd.MM.yyyy") : "offen";
    public static string Month(string iso) => DateOnly.TryParseExact(iso, "yyyy-MM-dd", out var d) ? d.ToString("MMMM", De) : "";
    public static string Moved(KpiRelease r) => r.Moves == 0 ? "nein"
        : $"{r.Moves}×" + (r.MoveDays != 0 ? $" ({(r.MoveDays > 0 ? "+" : "−")}{Math.Abs(r.MoveDays)} {(Math.Abs(r.MoveDays) == 1 ? "Tag" : "Tage")})" : "");
    public static string Lead(int? days) => days is { } d ? $"{d} {(d == 1 ? "Tag" : "Tage")}" : "–";
    public static string ResultText(KpiRelease r) => r.Result.Length > 0 ? r.Result
        : r.LiveRollback ? "Zurückgerollt (Nachbetrachtung offen)" : "Nachbetrachtung offen";

    /// <summary>Tabelle der Releases, neueste Einführung zuerst.</summary>
    public static List<KpiRelease> Sorted(IEnumerable<KpiRelease> list) =>
        list.OrderByDescending(r => r.Planned.Length > 0 ? r.Planned : r.Go.ToString("yyyy-MM-dd")).ThenByDescending(r => r.Id).ToList();

    public static readonly string[] Header = ["Release", "Kunde", "Einführung", "Go", "Verschoben nach Go", "Durchlaufzeit", "Ausnahmen", "Ergebnis"];

    public static List<string[]> Rows(IEnumerable<KpiRelease> list) => Sorted(list).Select(r => new[]
    {
        r.Name, r.Customer, Day(r.Planned), r.Go.ToString("dd.MM.yyyy"), Moved(r), Lead(r.LeadDays), r.Exceptions.ToString(CultureInfo.InvariantCulture), ResultText(r),
    }).ToList();
}
