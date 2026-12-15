using System.Text.RegularExpressions;
using ReleaseMaster.Api;

namespace ReleaseMaster.Domain;

/// <summary>Stand einer Applikation bei einem Kunden gegenüber der Zielversion.</summary>
public sealed record RolloutCell(long AppId, string Customer, string Version, string State, string Label, string Note,
    long ReleaseId, string ReleaseName, string ReleasePlanned, string HoldUntil, string HoldReason, bool Recurring, string Reason);

/// <summary>
/// Gleiche Applikation bei mehreren Kunden. Jede Zeile der Applikationsliste ist die Zuordnung einer Applikation zu einem Kunden
/// (eigene Version, «Immer dabei», Sperre). Zusammengehalten werden die Zeilen über den Namen. Pro Name gibt es höchstens eine
/// Zielversion; jeder Kunde, der sie noch nicht hat, bekommt sie als Vorschlag für sein nächstes Release und wird einzeln
/// entschieden: übernehmen, aufs nächste Release verschieben oder mit Grund auslassen. Gesperrte Zuordnungen bleiben stehen.
/// </summary>
public static partial class Rollouts
{
    public const string Current = "aktuell", Open = "offen", Planned = "eingeplant", Later = "verschoben", Skipped = "ausgelassen",
        Held = "gesperrt", Retired = "ausser Betrieb", NoTarget = "ohne Ziel";
    public const int MaxReason = 300;

    /// <summary>Vergleicht Versionen Teil für Teil (8.10 nach 8.9). Teile mit Ziffern zählen als Zahl, sonst als Text.
    /// Ein Teil mit Zahl und Buchstaben (9a) zählt zuerst nach der Zahl, dann nach dem Zusatz (9 vor 9a vor 9b, alle vor 10).
    /// Ein Vorab-Zusatz (beta, rc …) ist älter als die Version ohne ihn (8.5.0-beta vor 8.5.0).</summary>
    public static int Compare(string a, string b)
    {
        var x = Regex.Split(a.Trim(), @"[.\-_ +]+").Where(s => s.Length > 0).ToArray();
        var y = Regex.Split(b.Trim(), @"[.\-_ +]+").Where(s => s.Length > 0).ToArray();
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var p = i < x.Length ? x[i] : "0";
            var q = i < y.Length ? y[i] : "0";
            int c;
            var (pn, ps) = Part(p);
            var (qn, qs) = Part(q);
            if (pn is { } m && qn is { } n) c = m != n ? m.CompareTo(n) : string.Compare(ps, qs, StringComparison.OrdinalIgnoreCase);
            else if (pn is null && qn is not null && Pre().IsMatch(p)) c = -1;
            else if (qn is null && pn is not null && Pre().IsMatch(q)) c = 1;
            else c = string.Compare(p, q, StringComparison.OrdinalIgnoreCase);
            if (c != 0) return Math.Sign(c);
        }
        return 0;
    }

    /// <summary>Führende Zahl eines Teils und der Rest («9a» → 9, «a»); ohne führende Zahl null.</summary>
    private static (long? Number, string Suffix) Part(string s)
    {
        var i = 0;
        while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
        return i > 0 && long.TryParse(s[..i], out var n) ? (n, s[i..]) : (null, s);
    }

    [GeneratedRegex(@"^(alpha|beta|rc|pre|preview|dev|snapshot)\d*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pre();

    public static bool Same(string a, string b) => a.Trim().Equals(b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Der Kunde hat das Ziel schon: gleiche Schreibweise, gleichwertig (8.5 und 8.5.0) oder neuer.</summary>
    public static bool UpToDate(string have, string target) => Same(have, target) || have.Trim().Length > 0 && Compare(have, target) >= 0;

    public sealed record Target(string Name, string Version, string Source, string SetAt, string SetBy);

    public static Dictionary<string, Target> Targets(Db db) => db.Query("SELECT name, version, source, set_at, set_by FROM app_targets",
        r => new Target(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)))
        .ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);

    public static Target? TargetOf(Db.Tx tx, string name) => tx.Read("SELECT name, version, source, set_at, set_by FROM app_targets WHERE name=$a",
        r => new Target(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)), name.Trim()).FirstOrDefault();

    private sealed record Row(long AppId, string Version, string State, long ReleaseId, string Reason, string ReleaseName, string ReleasePlanned, bool ReleaseOpen);

    /// <summary>Entscheide je Zuordnung und Version, mit dem Release, auf das sie sich beziehen (fehlt es, gilt der Entscheid nicht mehr).</summary>
    private static Dictionary<(long, string), Row> Decisions(Db db) => db.Query("""
        SELECT o.app_id, o.version, o.state, o.release_id, o.reason, COALESCE(r.name, ''), COALESCE(r.planned, ''),
               CASE WHEN r.id IS NOT NULL AND r.archived_at='' AND r.status<>'Freigegeben' THEN 1 ELSE 0 END, CASE WHEN r.id IS NOT NULL THEN 1 ELSE 0 END,
               CASE WHEN EXISTS(SELECT 1 FROM release_apps ra WHERE ra.release_id=o.release_id AND ra.app_id=o.app_id) THEN 1 ELSE 0 END
        FROM app_rollouts o LEFT JOIN releases r ON r.id=o.release_id
        """, r => (Row: new Row(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetInt64(7) == 1),
            Exists: r.GetInt64(8) == 1, Linked: r.GetInt64(9) == 1))
        // Ausgelassen gilt immer. Verschoben braucht das Release, eingeplant zusätzlich die Verknüpfung mit der Applikation
        // (wer sie im Cockpit wieder entfernt, bekommt den Vorschlag erneut).
        .Where(x => x.Row.State == Skipped || x.Exists && (x.Row.State != Planned || x.Linked))
        .GroupBy(x => (x.Row.AppId, x.Row.Version.ToLowerInvariant())).ToDictionary(g => g.Key, g => g.First().Row);

    private static string Today => DateTime.Now.ToString("yyyy-MM-dd");

    /// <summary>Stand jeder Zuordnung (Zeile der Applikationsliste) gegenüber der Zielversion ihres Namens.</summary>
    public static List<RolloutCell> Cells(Db db)
    {
        var targets = Targets(db);
        var dec = Decisions(db);
        var today = Today;
        return db.Query("SELECT id, name, customer, version, status, recurring, hold_until, hold_reason FROM applications ORDER BY name, customer",
            r => (Id: r.GetInt64(0), Name: r.GetString(1), Customer: r.GetString(2), Version: r.GetString(3), Status: r.GetString(4),
                Recurring: r.GetInt64(5) == 1, HoldUntil: r.GetString(6), HoldReason: r.GetString(7)))
            .Select(a =>
            {
                var held = a.HoldUntil.Length > 0 && string.CompareOrdinal(a.HoldUntil, today) >= 0;
                RolloutCell Cell(string state, string label, string note, Row? d = null) => new(a.Id, a.Customer, a.Version, state, label, note,
                    d?.ReleaseId ?? 0, d?.ReleaseName ?? "", d?.ReleasePlanned ?? "", held ? a.HoldUntil : "", held ? a.HoldReason : "", a.Recurring, d?.Reason ?? "");
                if (a.Status == "Ausser Betrieb") return Cell(Retired, "ausser Betrieb", "");
                if (!targets.TryGetValue(a.Name, out var t)) return Cell(NoTarget, a.Version.Length > 0 ? a.Version : "–", "", null);
                if (Same(a.Version, t.Version)) return Cell(Current, a.Version, "");
                if (a.Version.Length > 0 && Compare(a.Version, t.Version) >= 0) return Cell(Current, a.Version, Compare(a.Version, t.Version) > 0 ? "neuer als das Ziel " + t.Version : "");
                if (held) return Cell(Held, a.Version.Length > 0 ? a.Version : "–", $"gesperrt bis {Ch(a.HoldUntil)}" + (a.HoldReason.Length > 0 ? ": " + a.HoldReason : ""));
                if (dec.TryGetValue((a.Id, t.Version.ToLowerInvariant()), out var d))
                {
                    if (d.State == Planned && d.ReleaseOpen) return Cell(Planned, a.Version.Length > 0 ? a.Version : "–", $"→ {t.Version} in {d.ReleaseName}" + (d.ReleasePlanned.Length > 0 ? $" ({Ch(d.ReleasePlanned)})" : ""), d);
                    if (d.State == Planned) return Cell(Planned, a.Version.Length > 0 ? a.Version : "–", $"→ {t.Version} in {d.ReleaseName}, Version noch nicht übernommen (Cockpit des Release oder Inventar)", d);
                    if (d.State == Later) return Cell(Later, a.Version.Length > 0 ? a.Version : "–", $"→ {t.Version} nach {d.ReleaseName}", d);
                    if (d.State == Skipped) return Cell(Skipped, a.Version.Length > 0 ? a.Version : "–", $"{t.Version} ausgelassen" + (d.Reason.Length > 0 ? ": " + d.Reason : ""), d);
                }
                return Cell(Open, a.Version.Length > 0 ? a.Version : "–", $"→ {t.Version}, noch in keinem Release");
            }).ToList();
    }

    private static string Ch(string iso) => DateOnly.TryParseExact(iso, "yyyy-MM-dd", out var d) ? d.ToString("dd.MM.yyyy") : iso;

    /// <summary>Nächstes offenes Release eines Kunden ab heute (nicht freigegeben, nicht archiviert). Optional erst nach einem Termin.</summary>
    public static (long Id, string Name, string Planned)? NextRelease(Db.Tx tx, string customer, string after = "")
    {
        var from = string.CompareOrdinal(after, Today) > 0 ? after : Today;
        var strict = after.Length > 0 && string.CompareOrdinal(after, Today) >= 0;
        return tx.Read($"""
            SELECT id, name, planned FROM releases WHERE lower(trim(customer))=lower(trim($a)) AND archived_at='' AND delete_requested_by='' AND status<>'Freigegeben'
              AND planned<>'' AND planned{(strict ? ">" : ">=")}$b ORDER BY planned, id LIMIT 1
            """, r => (r.GetInt64(0), r.GetString(1), r.GetString(2)), customer, from)
            .Select(x => ((long, string, string)?)x).FirstOrDefault();
    }

    /// <summary>Eintrag für die Verteilung einer Version an einen Kunden. Testnachweis und Rollback bleiben offen.</summary>
    public static EntryIn EntryFor(string name, string from, string to, string owner) => new(
        "Neu", Cut($"{name} {(from.Length > 0 ? from : "?")} → {to}", Limits.Title),
        $"Aktualisierung von {name} auf Version {to}" + (from.Length > 0 ? $" (bisher {from})." : "."), name, "",
        Owner: string.IsNullOrWhiteSpace(owner) ? null : owner);

    public static string Key(long appId, string version) => $"roll:{appId}:{version}";

    public static (long AppId, string Version)? ParseKey(string key)
    {
        var p = key.Split(':', 3);
        return p.Length == 3 && p[0] == "roll" && long.TryParse(p[1], out var id) ? (id, p[2]) : null;
    }

    private static string Cut(string s, int max) { s = (s ?? "").Trim(); return s.Length > max ? s[..max] : s; }

    /// <summary>Hält einen Entscheid fest (ersetzt einen früheren für dieselbe Zuordnung und Version).</summary>
    public static void Decide(Db.Tx tx, long appId, string version, string state, long releaseId, string reason, string user) => tx.Upsert("app_rollouts", ["app_id", "version"],
        ["app_id", "version", "state", "release_id", "reason", "decided_by", "decided_at"], appId, version.Trim(), state, releaseId, reason, user, DateTime.UtcNow.ToString("o"));

    /// <summary>
    /// Vorschläge des Autopiloten für ein Release: Applikationen des Kunden, die die Zielversion noch nicht haben, nicht gesperrt sind,
    /// nicht ausgelassen wurden und nicht schon in einem anderen offenen Release eingeplant oder auf ein späteres verschoben sind.
    /// </summary>
    public static List<(long AppId, string Name, string From, string To, string Owner)> Due(Db db, ReleaseRow r)
    {
        if (r.Customer.Trim().Length == 0) return [];
        var targets = Targets(db);
        if (targets.Count == 0) return [];
        var dec = Decisions(db);
        var planned = r.Planned;
        var holdDay = planned.Length > 0 ? planned : Today;
        var list = new List<(long, string, string, string, string)>();
        var apps = db.Query("SELECT id, name, version, owner, hold_until FROM applications WHERE lower(trim(customer))=lower(trim($a)) AND status='Aktiv' ORDER BY name",
            x => (Id: x.GetInt64(0), Name: x.GetString(1), Version: x.GetString(2), Owner: x.GetString(3), Hold: x.GetString(4)), r.Customer);
        foreach (var a in apps)
        {
            if (!targets.TryGetValue(a.Name, out var t)) continue;
            if (UpToDate(a.Version, t.Version)) continue;
            // Gesperrt bis nach dem Einführungstag dieses Release: nicht vorschlagen.
            if (a.Hold.Length > 0 && string.CompareOrdinal(a.Hold, holdDay) >= 0) continue;
            if (dec.TryGetValue((a.Id, t.Version.ToLowerInvariant()), out var d))
            {
                if (d.State == Skipped) continue;
                if (d.State == Planned && d.ReleaseId != r.Id) continue;
                if (d.State == Later && (d.ReleaseId == r.Id || string.CompareOrdinal(planned, d.ReleasePlanned) <= 0)) continue;
            }
            list.Add((a.Id, a.Name, a.Version, t.Version, a.Owner));
        }
        return list;
    }

    /// <summary>
    /// Merkt sich eine Version, die eingelesen wurde (Inventar). Sie wird Zielversion, wenn sie neuer ist als die bisherige, oder wenn
    /// es noch keine gibt und die Applikation bei mehreren Kunden steht und diese Version die neueste von allen ist. Gibt true zurück,
    /// wenn sich das Ziel geändert hat.
    /// </summary>
    public static bool NoteVersion(Db.Tx tx, string name, string version, string source, string user)
    {
        var v = version.Trim();
        if (v.Length == 0 || v.Length > 200) return false;
        var t = TargetOf(tx, name);
        if (t is not null)
        {
            if (Compare(v, t.Version) <= 0) return false;
        }
        else
        {
            var others = tx.Read("SELECT version FROM applications WHERE name=$a AND status='Aktiv'", r => r.GetString(0), name.Trim());
            if (others.Count < 2 || others.Any(o => o.Trim().Length > 0 && Compare(o, v) > 0) || others.All(o => Same(o, v))) return false;
        }
        SetTarget(tx, name, v, source, user);
        return true;
    }

    public static void SetTarget(Db.Tx tx, string name, string version, string source, string user)
    {
        var old = TargetOf(tx, name);
        tx.Upsert("app_targets", ["name"], ["name", "version", "source", "set_at", "set_by"], name.Trim(), version.Trim(), Cut(source, 300), DateTime.UtcNow.ToString("o"), user);
        var n = (long)tx.Scalar("""
            SELECT COUNT(*) FROM applications WHERE name=$a AND status='Aktiv' AND lower(trim(version))<>lower(trim($b))
            """, name.Trim(), version.Trim())!;
        tx.Audit(user, "Zielversion gesetzt", $"{name.Trim()}: {(old is null ? "keine" : old.Version)} → {version.Trim()} ({Cut(source, 300)}), {n} Kunden ohne diese Version");
    }
}
