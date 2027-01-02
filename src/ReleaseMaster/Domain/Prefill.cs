using System.Text.Json;
using System.Text.RegularExpressions;
using ReleaseMaster.Api;

namespace ReleaseMaster.Domain;

/// <summary>Ein Vorschlag für ein leeres Feld. Source: «Heat», «Regel» (frühere Einträge, Applikationsliste, feste
/// Zuordnung). From sagt genau, woher der Wert stammt.</summary>
public sealed record FieldProposal(string Field, string Label, string Value, string Source, string From);

/// <summary>
/// Füllt leere Pflichtfelder eines Eintrags vor: aus dem Heat-Change (Spalten des Exports), aus früheren Einträgen mit
/// denselben betroffenen Systemen und aus der Applikationsliste. Ohne Sprachmodell und ohne Datenversand. Testnachweis,
/// Rollback und verantwortliche Person kommen nur aus Heat oder früheren Daten, nie aus einer KI. Nichts wird gespeichert.
/// </summary>
public static class Prefill
{
    public static readonly string[] DescriptionCols = ["description", "beschreibung", "details", "symptom"];
    public static readonly string[] OwnerCols = ["owner", "verantwortlich", "verantwortliche person", "besitzer", "assignee", "change owner"];
    public static readonly string[] TestCols = ["test plan", "testplan", "test evidence", "testnachweis", "test result", "testergebnis", "testing", "test"];
    public static readonly string[] BackoutCols = ["backout plan", "backout", "rollback", "rückfall", "fallback", "rücksprung"];
    public static readonly string[] RiskCols = ["risk level", "risk", "risiko", "impact", "auswirkung"];
    public static readonly string[] DowntimeCols = ["downtime", "outage", "ausfall", "unterbruch", "unterbrechung", "service interruption"];
    public static readonly string[] TypeCols = ["category", "kategorie", "change type", "type", "typ"];

    private static readonly Dictionary<string, string> Labels = new()
    {
        ["title"] = "Titel", ["description"] = "Beschreibung", ["category"] = "Art der Änderung", ["reference"] = "Ticket",
        ["owner"] = "Verantwortliche Person", ["testEvidence"] = "Testnachweis", ["rollback"] = "Rollback",
        ["impactLevel"] = "Auswirkung", ["downtime"] = "Unterbrechung", ["impact"] = "Betroffene Systeme",
    };

    private static string Cut(string s, int max) { s = Regex.Replace(s ?? "", @"[ \t]+", " ").Trim(); return s.Length > max ? s[..max] : s; }

    // ---------- Zuordnungen von Heat-Werten auf die festen Listen ----------

    private static bool Has(string v, params string[] words) => words.Any(w => Regex.IsMatch(v, @"(?<![\p{L}])" + Regex.Escape(w) + @"(?![\p{L}])", RegexOptions.IgnoreCase));

    /// <summary>Rollback aus dem Backout-Plan: getestet, nicht möglich oder nur beschrieben.</summary>
    public static string? RollbackOf(string v)
    {
        v = v.Trim();
        if (v.Length == 0) return null;
        if (Has(v, "nicht möglich", "not possible", "kein rollback", "no rollback", "keiner", "none", "n/a")) return Risk.Rollbacks[2];
        if (Has(v, "getestet", "tested", "yes", "ja") && !Has(v, "nicht getestet", "not tested", "untested", "ungetestet")) return Risk.Rollbacks[0];
        return Risk.Rollbacks[1];
    }

    public static string? ImpactOf(string v)
    {
        if (Has(v, "high", "hoch", "major", "critical", "kritisch", "sehr hoch")) return Risk.ImpactLevels[2];
        if (Has(v, "medium", "mittel", "moderate", "moderat")) return Risk.ImpactLevels[1];
        if (Has(v, "low", "gering", "tief", "minor", "niedrig")) return Risk.ImpactLevels[0];
        return null;
    }

    public static string? DowntimeOf(string v)
    {
        v = v.Trim();
        if (v.Length == 0) return null;
        if (Has(v, "keine", "kein", "none", "no", "nein") || Regex.IsMatch(v, @"^0+\s*(min|minuten|minutes|h|std)?\.?$", RegexOptions.IgnoreCase)) return Risk.Downtimes[0];
        if (Regex.Match(v, @"(\d+)\s*(h|std|stunde|hour)", RegexOptions.IgnoreCase) is { Success: true }) return Risk.Downtimes[2];
        if (Regex.Match(v, @"(\d+)\s*(m|min)", RegexOptions.IgnoreCase) is { Success: true } m)
            return int.TryParse(m.Groups[1].Value, out var minutes) && minutes < 30 ? Risk.Downtimes[1] : Risk.Downtimes[2];
        return null;
    }

    public static string? CategoryOf(string v)
    {
        if (Has(v, "security", "sicherheit", "patch", "cve")) return "Sicherheit";
        if (Has(v, "breaking")) return "Breaking Change";
        if (Has(v, "bug", "fix", "incident", "fehler", "störung", "korrektur")) return "Fehlerbehebung";
        if (Has(v, "feature", "new", "neu", "erweiterung", "enhancement")) return "Neu";
        return null;
    }

    private static Dictionary<string, string> Parse(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    /// <summary>Vorschläge für die leeren Felder. <paramref name="current"/> sind die Werte im Formular (auch ungespeichert);
    /// <paramref name="heatNumber"/> wählt einen Change, sonst die erste Nummer im Feld «Heat-Ticket».</summary>
    public static List<FieldProposal> ForEntry(Db db, long entryId, long releaseId, IReadOnlyDictionary<string, string> current, string? heatNumber = null)
    {
        var list = new List<FieldProposal>();
        string Cur(string f) => current.TryGetValue(f, out var v) ? v.Trim() : "";
        void Add(string field, string? value, string source, string from)
        {
            if (string.IsNullOrWhiteSpace(value) || Cur(field).Length > 0 || list.Any(p => p.Field == field)) return;
            list.Add(new(field, Labels[field], Cut(value, field is "description" ? Limits.Text : Limits.Reference), source, from));
        }

        // 1 Heat-Change
        var number = heatNumber?.Trim().TrimStart('0') is { Length: > 0 } n ? n : HeatSettings.Numbers(Cur("reference")).FirstOrDefault();
        if (number is not null && db.Query("SELECT subject, extra FROM heat_changes WHERE number=$a", r => (r.GetString(0), r.GetString(1)), number).FirstOrDefault() is { Item1: not null } c)
        {
            var extra = Parse(c.Item2);
            string Col(string[] names, out string which)
            {
                foreach (var nm in names)
                    foreach (var (k, v) in extra) if (string.Equals(k.Trim(), nm, StringComparison.OrdinalIgnoreCase) && v.Trim().Length > 0) { which = k.Trim(); return v; }
                foreach (var nm in names)
                    foreach (var (k, v) in extra) if (k.Contains(nm, StringComparison.OrdinalIgnoreCase) && v.Trim().Length > 0) { which = k.Trim(); return v; }
                which = ""; return "";
            }
            var src = $"Change {number}";
            Add("reference", "CHG " + number, "Heat", src);
            Add("title", c.Item1, "Heat", src + ", Titel");
            var d = Col(DescriptionCols, out var dc); Add("description", d, "Heat", $"{src}, Spalte «{dc}»");
            var o = Col(OwnerCols, out var oc); Add("owner", o, "Heat", $"{src}, Spalte «{oc}»");
            var t = Col(TestCols, out var tc); Add("testEvidence", t, "Heat", $"{src}, Spalte «{tc}»");
            var b = Col(BackoutCols, out var bc); Add("rollback", RollbackOf(b), "Regel", $"{src}, Spalte «{bc}»: «{Cut(b, 60)}»");
            var ri = Col(RiskCols, out var rc); Add("impactLevel", ImpactOf(ri), "Regel", $"{src}, Spalte «{rc}»: «{Cut(ri, 40)}»");
            var dt = Col(DowntimeCols, out var dtc); Add("downtime", DowntimeOf(dt), "Regel", $"{src}, Spalte «{dtc}»: «{Cut(dt, 40)}»");
            var ty = Col(TypeCols, out var tyc); Add("category", CategoryOf(ty), "Regel", $"{src}, Spalte «{tyc}»: «{Cut(ty, 40)}»");
        }

        // 2 Applikationsliste: verantwortliche Person der Applikation, die unter «Betroffene Systeme» steht.
        var impact = Cur("impact");
        if (impact.Length == 0)
        {
            // Applikationen des Releases, wenn es genau eine ist.
            var apps = db.Query("SELECT a.name FROM release_apps ra JOIN applications a ON a.id=ra.app_id WHERE ra.release_id=$a", r => r.GetString(0), releaseId);
            if (apps.Count == 1) { Add("impact", apps[0], "Regel", "Einzige Applikation des Releases"); impact = apps[0]; }
        }
        if (impact.Length > 0)
        {
            var app = db.Query("SELECT name, owner FROM applications WHERE owner<>'' ORDER BY length(name) DESC", r => (Name: r.GetString(0), Owner: r.GetString(1)))
                .FirstOrDefault(a => impact.Contains(a.Name, StringComparison.OrdinalIgnoreCase));
            if (app.Name is not null) Add("owner", app.Owner, "Regel", $"Applikationsliste, verantwortlich für {app.Name}");

            // 3 Frühere Einträge mit denselben betroffenen Systemen (anderes Release, neuester zuerst).
            var prev = db.Query($"""
                SELECT {string.Join(", ", Entry.Columns.Split(", ").Select(c => "e." + c))}, r.name FROM entries e JOIN releases r ON r.id=e.release_id
                WHERE e.id<>$a AND e.release_id<>$b AND lower(trim(e.impact))=lower($c) ORDER BY r.planned DESC, e.id DESC LIMIT 5
                """, r => (E: Entry.Read(r), Release: r.GetString(Entry.ColumnCount)), entryId, releaseId, impact);
            foreach (var (e, rel) in prev)
            {
                var from = $"Früherer Eintrag «{Cut(e.Title, 40)}», Release {rel}";
                Add("owner", e.Owner, "Regel", from);
                Add("downtime", e.Downtime, "Regel", from);
                Add("impactLevel", e.ImpactLevel, "Regel", from);
                Add("category", e.Category, "Regel", from);
                // Testnachweis und Rollback gelten nur für diese Änderung: nie von früher übernehmen.
            }
        }
        return list;
    }

    /// <summary>Vorschlag für ein neues Release: Name aus Kunde und Monat, Datum am nächsten Wartungstag ausserhalb aller
    /// Freeze-Fenster und ohne anderes Release dieses Kunden am selben Tag, frühestens in einer Woche.</summary>
    public static (string Name, string Planned, string Why) ForRelease(Db db, IConfiguration cfg, string customer, DateOnly today)
    {
        var freezes = CockpitApi.Freezes(db, customer);
        var maintenance = CalendarApi.MaintenanceDays(db, cfg);
        var taken = db.Query("SELECT planned FROM releases WHERE lower(customer)=lower($a) AND archived_at=''", r => r.GetString(0), customer.Trim()).ToHashSet();
        DateOnly? day = today.AddDays(6);
        for (var i = 0; i < 20 && day is { } d0; i++)
        {
            day = Tips.NextFreeDay(d0, freezes, maintenance);
            if (day is { } d && !taken.Contains(d.ToString("yyyy-MM-dd"))) break;
        }
        var shortName = Regex.Replace(customer.Trim(), @"\s+(AG|SA|GmbH|AG\.)$", "", RegexOptions.IgnoreCase);
        var basis = day ?? today.AddMonths(1);
        var name = (shortName.Length > 0 ? shortName + " " : "") + basis.ToString("yyyy.MM");
        var why = day is { } x
            ? $"{Tips.DayName(x)}, {x:dd.MM.yyyy}: " + (maintenance.Length > 0 ? $"nächster Wartungstag ({string.Join(", ", maintenance)})" : "nächster Werktag") +
              " ausserhalb aller Freeze-Fenster" + (customer.Trim().Length > 0 ? ", kein anderes Release dieses Kunden am selben Tag." : ".")
            : "Kein freier Tag in den nächsten Monaten gefunden.";
        return (name, day?.ToString("yyyy-MM-dd") ?? "", why);
    }
}
