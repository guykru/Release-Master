using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ReleaseMaster.Api;

namespace ReleaseMaster.Domain;

/// <summary>Ein Vorschlag des Autopiloten: ein Eintrag mit Quelle. Kind: heat, rollout, recurring, inventory, incident.</summary>
public sealed record AutoProposal(string Key, string Kind, string Source, string Title, string Detail, EntryIn Entry, string[] Open);

/// <summary>Was der Autopilot für ein Release gefunden hat, und was er bewusst nicht vorschlägt (mit Grund).</summary>
public sealed record AutoPlan(string From, string To, List<AutoProposal> Proposals, List<string> Notes);

/// <summary>
/// Release-Autopilot: stellt einen Entwurf aus vorhandenen Daten zusammen. Quellen: vom CAB genehmigte Heat-Changes mit
/// geplantem Datum im Zeitfenster, Applikationen «Immer dabei», neue Windows-Updates und Versionen aus dem Inventar,
/// gelöste Incidents mit Fix im Release. Ohne Sprachmodell und ohne Datenversand. Alles ist ein Vorschlag: jeder Eintrag
/// trägt seine Quelle und wartet auf eine Bestätigung durch eine Person, bevor ein Go möglich ist.
/// </summary>
public static class Autopilot
{
    /// <summary>So steht der Autopilot im Audit-Trail und als Autor; das sperrt keine Person für die Freigabe.</summary>
    public const string User = "System (Autopilot)";

    public static readonly string[] DateCols = ["scheduled start", "geplanter start", "planned start", "start date", "startdatum", "geplantes datum",
        "scheduled", "geplant", "termin", "implementation date", "umsetzung", "durchführung", "planned"];
    public static readonly string[] CustomerCols = ["customer", "kunde", "company", "firma", "organisation", "organization", "mandant", "client", "auftraggeber"];
    public static readonly string[] ResolvedCols = ["resolved", "gelöst am", "resolution date", "closed", "geschlossen am", "erledigt am"];
    public static readonly string[] ResolutionCols = ["resolution", "lösung", "loesung", "solution", "fix", "massnahme"];
    private static readonly string[] ResolvedStatus = ["resolved", "closed", "gelöst", "geschlossen", "erledigt", "fixed", "behoben"];

    private static Dictionary<string, string> Parse(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    private static string Cut(string s, int max) { s = (s ?? "").Trim(); return s.Length > max ? s[..max] : s; }

    private static readonly string[] DateFormats = ["yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ssZ", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss",
        "dd.MM.yyyy", "d.M.yyyy", "dd-MM-yyyy", "dd-MM-yyyy HH:mm:ss", "d-M-yyyy H:mm:ss", "dd-MM-yyyy HH:mm", "dd.MM.yyyy HH:mm", "d.M.yyyy HH:mm", "dd.MM.yyyy HH:mm:ss", "dd.MM.yy", "M/d/yyyy", "M/d/yyyy h:mm tt", "M/d/yyyy h:mm:ss tt",
        "M/d/yyyy HH:mm", "MM/dd/yyyy", "MM/dd/yyyy HH:mm", "yyyyMMdd"];

    /// <summary>Datum aus einem Heat- oder Inventar-Wert (ISO, Schweizer Schreibweise, amerikanisch). Ohne Kulturabhängigkeit.
    /// Werte mit Zeitzone zählen am Kalendertag der Ortszeit des Servers.</summary>
    public static DateOnly? ParseDate(string? value) => ParseTime(value) is { } t ? DateOnly.FromDateTime(t.ToLocalTime().DateTime) : null;

    /// <summary>Zeitpunkt aus einem Heat- oder Inventar-Wert; ohne Zeitzone gilt die Ortszeit des Servers. Unsinnige Werte: null.</summary>
    public static DateTimeOffset? ParseTime(string? value)
    {
        var v = (value ?? "").Trim();
        if (v.Length == 0 || v.Length > 64) return null;
        if (DateTime.TryParseExact(v, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal, out var d))
            return new DateTimeOffset(d);
        if (DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var o)) return o;
        // /Date(1700000000000)/ aus PowerShell
        if (Regex.Match(v, @"/Date\((\d{10,13})") is { Success: true } m && long.TryParse(m.Groups[1].Value, out var ms))
        {
            if (m.Groups[1].Value.Length < 13) ms *= 1000;
            if (ms < 0 || ms > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()) return null;
            return DateTimeOffset.FromUnixTimeMilliseconds(ms);
        }
        return null;
    }

    /// <summary>Zeitfenster: vom Tag nach dem vorherigen Release desselben Kunden bis zur Einführung, ohne Vorgänger 35 Tage.</summary>
    public static (DateOnly From, DateOnly To) Window(Db db, ReleaseRow r)
    {
        var to = DateOnly.TryParseExact(r.Planned, "yyyy-MM-dd", out var p) ? p : DateOnly.FromDateTime(DateTime.Now).AddDays(14);
        var prev = db.Query("SELECT MAX(planned) FROM releases WHERE id<>$a AND lower(customer)=lower($b) AND planned<>'' AND planned<$c",
            x => x.IsDBNull(0) ? "" : x.GetString(0), r.Id, r.Customer, to.ToString("yyyy-MM-dd")).FirstOrDefault() ?? "";
        var from = DateOnly.TryParseExact(prev, "yyyy-MM-dd", out var pd) ? pd.AddDays(1) : to.AddDays(-35);
        return (from, to);
    }

    private static string D(DateOnly d) => d.ToString("dd.MM.yyyy");

    /// <summary>Gehört ein Heat-Ticket zum Kunden des Release? Spalte Kunde/Firma (auch Heat-Namen der Kundenkartei), sonst eine
    /// Applikation des Kunden im Betreff oder in einer Spalte. Ohne Kunde im Release passt alles.</summary>
    public static (bool Ok, string How) MatchCustomer(ReleaseRow r, Customer? customer, List<AppRecord> appsOfCustomer, Dictionary<string, string> extra, string subject)
    {
        if (r.Customer.Length == 0) return (true, "");
        var col = HeatChangesApi.Pick(extra, CustomerCols);
        if (col.Length > 0)
            return customer is not null && Customers.MatchesHeat(customer, col) || col.Contains(r.Customer, StringComparison.OrdinalIgnoreCase)
                ? (true, $"Kunde «{Cut(col, 60)}»") : (false, "");
        var hay = subject + " " + string.Join(" ", extra.Values);
        var app = appsOfCustomer.Where(a => a.Name.Length >= 4).OrderByDescending(a => a.Name.Length)
            .FirstOrDefault(a => Regex.IsMatch(hay, @"(?<![\p{L}\p{N}])" + Regex.Escape(a.Name) + @"(?![\p{L}\p{N}])", RegexOptions.IgnoreCase));
        return app is null ? (false, "") : (true, $"Applikation {app.Name} des Kunden genannt");
    }

    /// <summary>Applikationen eines Kunden aus der Applikationsliste, ohne ausser Betrieb.</summary>
    public static List<AppRecord> AppsOf(Db db, string customer) => Apps.All(db).Where(a => customer.Length > 0 && a.Customer.Equals(customer, StringComparison.OrdinalIgnoreCase)
        && a.F["status"] != "Ausser Betrieb").ToList();

    /// <summary>Spalten aus Heat, ab wann ein Ticket besteht (für die Hypercare nach dem Go-Live).</summary>
    public static readonly string[] OpenedCols = ["created", "erstellt", "opened", "eröffnet", "gemeldet", "reported", "open date", "erfasst", "submitted"];

    internal static Dictionary<string, string> ParseExtra(string json) => Parse(json);

    /// <summary>Alle Vorschläge für ein Release. Was schon im Release steht oder in einem anderen Release verwendet wird, fehlt.</summary>
    public static AutoPlan Plan(Db db, long releaseId)
    {
        var r = ReleaseApi.Get(db, releaseId) ?? throw new InvalidOperationException("Release fehlt");
        var (from, to) = Window(db, r);
        var customer = Customers.Find(db, r.Customer);
        var entries = ReleaseApi.Entries(db, releaseId);
        var notes = new List<string>();
        var list = new List<AutoProposal>();
        var appsOfCustomer = AppsOf(db, r.Customer);
        var allRefs = db.Query("SELECT reference FROM entries WHERE reference<>''", x => x.GetString(0));
        var usedChanges = allRefs.SelectMany(HeatSettings.Numbers).ToHashSet();
        var usedIncidents = allRefs.SelectMany(HeatSettings.IncidentNumbers).ToHashSet();
        var text = string.Join("\n", entries.Select(e => e.Title + " " + e.Description + " " + e.Impact + " " + e.TextTech + " " + e.Reference));

        (bool Ok, string How) CustomerOf(Dictionary<string, string> extra, string subject) => MatchCustomer(r, customer, appsOfCustomer, extra, subject);

        // 1 Heat-Changes: vom CAB genehmigt, geplant im Zeitfenster, noch in keinem Release.
        var heat = HeatState.Load(db);
        if (heat.Active)
        {
            int noDate = 0, otherCustomer = 0, notApproved = 0;
            var changes = db.Query("SELECT number, status, subject, extra, short_title FROM heat_changes",
                x => (Number: x.GetString(0), Status: x.GetString(1), Subject: x.GetString(2), Extra: Parse(x.GetString(3)), Short: x.GetString(4)));
            foreach (var c in changes.OrderBy(c => long.TryParse(c.Number, out var n) ? n : 0))
            {
                if (usedChanges.Contains(c.Number)) continue;
                var when = ParseDate(HeatChangesApi.Pick(c.Extra, DateCols));
                if (when is null) { noDate++; continue; }
                if (when < from || when > to) continue;
                var (ok, how) = CustomerOf(c.Extra, c.Subject);
                if (!ok) { otherCustomer++; continue; }
                if (!heat.IsApproved(c.Number)) { notApproved++; continue; }
                var title = c.Short.Length > 0 ? c.Short : HeatNames.Suggest(c.Subject);
                var e = FromProposals(db, releaseId, new EntryIn(null, Cut(title.Length > 0 ? title : "Change " + c.Number, Limits.Title), null, null, "CHG " + c.Number), c.Number);
                var src = $"Change {c.Number}, geplant {D(when.Value)}, Status {c.Status}" + (how.Length > 0 ? ", " + how : "");
                list.Add(new("chg:" + c.Number, "heat", "Ticket", e.Title!, src, e, Open(e)));
            }
            if (notApproved > 0) notes.Add($"{notApproved} Changes im Zeitfenster sind noch nicht vom CAB genehmigt und fehlen deshalb.");
            if (noDate > 0) notes.Add($"{noDate} Changes ohne geplantes Datum im Ticket-System wurden nicht berücksichtigt.");
            if (otherCustomer > 0 && r.Customer.Length > 0) notes.Add($"{otherCustomer} Changes im Zeitfenster gehören zu einem anderen Kunden oder lassen sich keinem zuordnen. Namen des Kunden im Ticket-System in der Kundenkartei ergänzen.");
        }
        else notes.Add("Keine Tickets: unter Einstellungen › Ticket-System die Anbindung einrichten oder einen Export importieren.");

        // 2a Neue Zielversion einer Applikation, die dieser Kunde noch nicht hat (gleiche App bei mehreren Kunden).
        var rolling = new HashSet<long>();
        foreach (var d in Rollouts.Due(db, r))
        {
            if (text.Contains(d.Name, StringComparison.OrdinalIgnoreCase) && text.Contains(d.To, StringComparison.OrdinalIgnoreCase)) continue;
            var e = Rollouts.EntryFor(d.Name, d.From, d.To, d.Owner);
            rolling.Add(d.AppId);
            list.Add(new(Rollouts.Key(d.AppId, d.To), "rollout", "Neue Version", e.Title!,
                $"Zielversion {d.To} von {d.Name}, beim Kunden {(d.From.Length > 0 ? d.From : "ohne Version")}", e, Open(e)));
        }

        // 2 Applikationen «Immer dabei», die im Release noch keinen Eintrag haben. Text vom letzten Mal, Testnachweis und Rollback nie.
        var recurring = db.Query("""
            SELECT a.id, a.name, a.owner FROM release_apps ra JOIN applications a ON a.id=ra.app_id
            WHERE ra.release_id=$a AND a.recurring=1 AND a.status<>'Ausser Betrieb' ORDER BY a.name
            """, x => (Id: x.GetInt64(0), Name: x.GetString(1), Owner: x.GetString(2)), releaseId);
        foreach (var a in recurring)
        {
            // Mit neuer Version ersetzt deren Eintrag die wiederkehrende Wartung.
            if (rolling.Contains(a.Id) || text.Contains(a.Name, StringComparison.OrdinalIgnoreCase)) continue;
            var prev = db.Query($"""
                SELECT {string.Join(", ", Entry.Columns.Split(", ").Select(c => "e." + c))}, r.name FROM entries e JOIN releases r ON r.id=e.release_id
                WHERE e.release_id<>$a AND lower(e.impact) LIKE lower($b) ESCAPE '!' AND lower(trim(r.customer))=lower(trim($c)) ORDER BY r.planned DESC, e.id DESC LIMIT 5
                """, x => (E: Entry.Read(x), Release: x.GetString(Entry.ColumnCount)), releaseId, "%" + Data.SqlDialect.LikeLiteral(a.Name) + "%", r.Customer)
                .FirstOrDefault(x => Verify.Mentions(x.E.Impact, a.Name));
            EntryIn e;
            string src;
            if (prev.E is { } p)
            {
                e = new EntryIn(p.Category, p.Title, p.Description, p.Impact, "", Owner: p.Owner.Length > 0 ? p.Owner : a.Owner,
                    ImpactLevel: NullIfEmpty(p.ImpactLevel), Downtime: NullIfEmpty(p.Downtime), TextBusiness: p.TextBusiness, TextTech: p.TextTech, TextMgmt: p.TextMgmt);
                src = $"«Immer dabei» {a.Name}, Text aus Release {prev.Release} übernommen";
            }
            else
            {
                e = new EntryIn("Fehlerbehebung", Cut($"{a.Name}: wiederkehrende Wartung", Limits.Title), $"Wiederkehrende Wartung von {a.Name}.", a.Name, "",
                    Owner: NullIfEmpty(a.Owner));
                src = $"«Immer dabei» {a.Name}, erster Eintrag für diese Applikation";
            }
            list.Add(new("app:" + a.Id, "recurring", "Immer dabei", e.Title!, src, e, Open(e)));
        }

        // 3 Inventar: neue Windows-Updates und geänderte Versionen seit dem vorherigen Stand jedes Servers.
        if (r.Customer.Length > 0) InventoryProposals(db, r, from, appsOfCustomer, text, list, notes);

        // 4 Gelöste Incidents mit Fix in einem Release, im Zeitfenster gelöst.
        var incidents = db.Query("SELECT number, status, subject, extra, short_title FROM heat_incidents",
            x => (Number: x.GetString(0), Status: x.GetString(1), Subject: x.GetString(2), Extra: Parse(x.GetString(3)), Short: x.GetString(4)));
        var incNoDate = 0;
        foreach (var i in incidents.OrderBy(c => long.TryParse(c.Number, out var n) ? n : 0))
        {
            if (usedIncidents.Contains(i.Number)) continue;
            if (!ResolvedStatus.Any(s => i.Status.Contains(s, StringComparison.OrdinalIgnoreCase))) continue;
            var resolution = HeatChangesApi.Pick(i.Extra, ResolutionCols);
            if (!Regex.IsMatch(resolution, @"(release|update|patch|hotfix|version|fix|korrektur)", RegexOptions.IgnoreCase)) continue;
            // Erste Spalte mit einem lesbaren Datum («Resolved By» enthält einen Namen, kein Datum).
            var when = i.Extra.Where(kv => ResolvedCols.Any(c => kv.Key.Contains(c, StringComparison.OrdinalIgnoreCase)))
                .Select(kv => ParseDate(kv.Value)).FirstOrDefault(d => d is not null);
            if (when is not { } w) { incNoDate++; continue; }
            if (w < from || w > to) continue;
            var (ok, how) = CustomerOf(i.Extra, i.Subject);
            if (!ok) continue;
            var title = i.Short.Length > 0 ? i.Short : HeatNames.Suggest(i.Subject);
            var e = new EntryIn("Fehlerbehebung", Cut(title.Length > 0 ? title : "Incident " + i.Number, Limits.Title),
                Cut(HeatChangesApi.Pick(i.Extra, Prefill.DescriptionCols) is { Length: > 0 } d ? d : resolution, Limits.Text), null, "INC " + i.Number,
                Owner: NullIfEmpty(Cut(HeatChangesApi.Pick(i.Extra, Prefill.OwnerCols), Limits.Reference)));
            var src = $"Incident {i.Number}, {i.Status}" + (when is { } x ? $" am {D(x)}" : "") + $", Lösung «{Cut(resolution, 60)}»" + (how.Length > 0 ? ", " + how : "");
            list.Add(new("inc:" + i.Number, "incident", "Gelöster Incident", e.Title!, src, e, Open(e)));
        }
        if (incNoDate > 0) notes.Add($"{incNoDate} gelöste Incidents ohne lesbares Lösungsdatum wurden nicht berücksichtigt.");

        // Was Personen dem Autopiloten beigebracht haben: «Nie mehr für diesen Kunden» und Korrekturen pro Applikation.
        PilotLearn.ApplyTo(db, r.Customer, list, notes);

        return new AutoPlan(from.ToString("yyyy-MM-dd"), to.ToString("yyyy-MM-dd"), list, notes);
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    /// <summary>Eintrag aus einem Heat-Change mit den Vorschlägen der Regeln (Spalten des Exports, Applikationsliste, frühere Einträge).</summary>
    private static EntryIn FromProposals(Db db, long releaseId, EntryIn seed, string number)
    {
        var cur = new Dictionary<string, string> { ["reference"] = seed.Reference ?? "", ["title"] = seed.Title ?? "" };
        var p = Prefill.ForEntry(db, 0, releaseId, cur, number).ToDictionary(x => x.Field, x => x.Value);
        string? V(string f) => p.TryGetValue(f, out var v) && v.Length > 0 ? v : null;
        return seed with
        {
            Category = V("category") ?? Limits.Categories[0], Description = V("description") ?? "", Impact = V("impact"),
            Owner = V("owner"), TestEvidence = V("testEvidence"), Rollback = V("rollback"), ImpactLevel = V("impactLevel"), Downtime = V("downtime"),
        };
    }

    /// <summary>Was nach dem Vorschlag noch fehlt (Pflichtfelder für die Freigabe).</summary>
    internal static string[] Open(EntryIn e)
    {
        var o = new List<string>();
        if (string.IsNullOrWhiteSpace(e.Reference)) o.Add(Completeness.Ticket);
        if (string.IsNullOrWhiteSpace(e.TestEvidence)) o.Add(Completeness.Test);
        if (string.IsNullOrWhiteSpace(e.Owner)) o.Add(Completeness.Owner);
        if (string.IsNullOrWhiteSpace(e.Rollback)) o.Add(Completeness.Rollback);
        return o.ToArray();
    }

    // ---------- Inventar ----------

    public sealed record Snapshot(long Id, string Computer, string TakenAt, string ReadAt, string File, Inventory Inv);

    public static List<Snapshot> Snapshots(Db db, string customer) => db.Query(
        "SELECT id, computer, taken_at, read_at, file, content FROM inventory_snapshots WHERE customer=$a ORDER BY read_at, id",
        x => new Snapshot(x.GetInt64(0), x.GetString(1), x.GetString(2), x.GetString(3), x.GetString(4),
            JsonSerializer.Deserialize<Inventory>(x.GetString(5)) ?? new Inventory("", "", "", [], [])), customer.Trim());

    /// <summary>Stichtag eines Inventars: Zeitstempel aus der Datei, sonst wann es eingelesen wurde.</summary>
    public static DateOnly DayOf(Snapshot s) => ParseDate(s.TakenAt) ?? ParseDate(s.ReadAt) ?? DateOnly.MinValue;
    public static DateTimeOffset TimeOf(Snapshot s) => ParseTime(s.TakenAt) ?? ParseTime(s.ReadAt) ?? DateTimeOffset.MinValue;

    /// <summary>Speichert ein eingelesenes Inventar (gleiche Datei für denselben Kunden nur einmal). Grundlage für Autopilot und Soll/Ist.</summary>
    public static long SaveSnapshot(Db.Tx tx, string customer, Inventory inv, string file, string sha256, string user)
    {
        var existing = tx.Scalar("SELECT id FROM inventory_snapshots WHERE customer=$a AND sha256=$b", customer.Trim(), sha256);
        if (existing is long id) return id;
        var nid = tx.Insert("INSERT INTO inventory_snapshots(customer, computer, taken_at, read_at, file, sha256, content, read_by) VALUES($a,$b,$c,$d,$e,$f,$g,$h)",
            customer.Trim(), Cut(inv.Computer, 100), Cut(inv.Timestamp, 60), DateTime.UtcNow.ToString("o"), Cut(file, 200), sha256, JsonSerializer.Serialize(inv), user);
        tx.Audit(user, "Inventar gespeichert", $"#{nid} Server {Cut(inv.Computer, 100)}, Kunde {customer.Trim()}, {inv.Apps.Count} Programme, {inv.Kbs.Count} Updates, Datei {Cut(file, 200)}, SHA-256 {sha256}");
        return nid;
    }

    /// <summary>Versionen der Applikationen eines Kunden auf einem Server (über die gleiche Zuordnung wie beim Einlesen).</summary>
    public static Dictionary<long, string> VersionsOn(Db db, Inventory inv, List<AppRecord> apps, string customer)
    {
        // Alle gemerkten Zuordnungen in einer Abfrage statt einer je Programm (ein Inventar hat Hunderte Programme).
        var alias = db.Query("SELECT key, value FROM settings WHERE substring(key, 1, $a)=$b", x => (x.GetString(0), x.GetString(1)),
            InventoryReader.AliasPrefix.Length, InventoryReader.AliasPrefix).ToDictionary(x => x.Item1, x => x.Item2);
        var res = InventoryReader.Compute(inv, apps, customer, found =>
            alias.TryGetValue(InventoryReader.AliasKey(customer, found), out var v) && long.TryParse(v, out var id) ? id : null);
        return res.Rows.Where(x => x.AppId is not null).GroupBy(x => x.AppId!.Value).ToDictionary(g => g.Key, g => g.First().Version);
    }

    private static void InventoryProposals(Db db, ReleaseRow r, DateOnly from, List<AppRecord> apps, string text, List<AutoProposal> list, List<string> notes)
    {
        var snaps = Snapshots(db, r.Customer);
        if (snaps.Count == 0) { notes.Add("Kein Inventar dieses Kunden gespeichert. Inventar unter Applikationen › Inventar einlesen."); return; }
        var customerText = string.Join("\n", db.Query("SELECT e.title || ' ' || e.description FROM entries e JOIN releases r ON r.id=e.release_id WHERE lower(r.customer)=lower($a)",
            x => x.GetString(0), r.Customer));
        var kbs = new SortedDictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in snaps.GroupBy(s => s.Computer, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = g.OrderBy(DayOf).ThenBy(s => s.Id).ToList();
            var latest = ordered.LastOrDefault(s => DayOf(s) >= from);
            if (latest is null) continue;
            var before = ordered.LastOrDefault(s => s.Id != latest.Id && DayOf(s) < DayOf(latest));
            var known = before?.Inv.Kbs.Select(k => k.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var k in latest.Inv.Kbs)
            {
                var isNew = known is not null ? !known.Contains(k.Id) : ParseDate(k.InstalledOn) is { } d && d >= from;
                if (!isNew || customerText.Contains(k.Id, StringComparison.OrdinalIgnoreCase)) continue;
                if (!kbs.TryGetValue(k.Id, out var set)) kbs[k.Id] = set = new(StringComparer.OrdinalIgnoreCase);
                set.Add(latest.Computer.Length > 0 ? latest.Computer : latest.File);
            }
            // Versionen: nur mit einem früheren Stand desselben Servers vergleichbar.
            if (before is null) continue;
            var now = VersionsOn(db, latest.Inv, apps, r.Customer);
            var then = VersionsOn(db, before.Inv, apps, r.Customer);
            foreach (var (appId, ver) in now)
            {
                if (!then.TryGetValue(appId, out var old) || old == ver || ver.Length == 0) continue;
                var app = apps.First(a => a.Id == appId);
                var key = "ver:" + appId + ":" + ver;
                if (list.Any(p => p.Key == key) || text.Contains(app.Name, StringComparison.OrdinalIgnoreCase) && text.Contains(ver)) continue;
                var e = new EntryIn("Neu", Cut($"{app.Name} {old} → {ver}", Limits.Title),
                    $"Laut Inventar von {latest.Computer} wurde {app.Name} von Version {old} auf {ver} aktualisiert.", app.Name, "",
                    Owner: NullIfEmpty(app.F["owner"]));
                list.Add(new(key, "inventory", "Inventar", e.Title!, $"Inventar {latest.Computer}, {app.Name}: {before.File} ({D(DayOf(before))}) → {latest.File} ({D(DayOf(latest))})", e, Open(e)));
            }
        }
        if (kbs.Count > 0)
        {
            var servers = kbs.Values.SelectMany(x => x).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
            var e = new EntryIn("Sicherheit", Cut("Windows-Updates " + DateOnly.TryParseExact(r.Planned, "yyyy-MM-dd", out var p) switch { true => p.ToString("MM.yyyy"), _ => "" }, Limits.Title).Trim(),
                Cut("Installierte Windows-Updates: " + string.Join(", ", kbs.Keys) + ". Server: " + string.Join(", ", servers) + ".", Limits.Text), "Windows Server", "");
            list.Add(new("kb:" + string.Join(",", kbs.Keys), "inventory", "Inventar", e.Title!,
                $"{kbs.Count} neue Windows-Updates auf {servers.Count} {(servers.Count == 1 ? "Server" : "Servern")} laut Inventar", e, Open(e)));
        }
    }

    // ---------- Übernehmen ----------

    /// <summary>Legt die gewählten Vorschläge als Einträge an (alle, wenn <paramref name="keys"/> null ist). Jeder Eintrag trägt seine Quelle
    /// und gilt als unbestätigt. Gibt die neuen Eintrags-IDs zurück.</summary>
    public static List<long> Apply(Db db, long releaseId, IReadOnlyCollection<string>? keys, string user) =>
        ApplyKeys(db, releaseId, keys, user).Select(x => x.Id).ToList();

    /// <summary>Wie <see cref="Apply"/>, mit dem Schlüssel des Vorschlags zu jedem angelegten Eintrag.</summary>
    public static List<(string Key, long Id)> ApplyKeys(Db db, long releaseId, IReadOnlyCollection<string>? keys, string user)
    {
        var plan = Plan(db, releaseId);
        var chosen = plan.Proposals.Where(p => keys is null || keys.Contains(p.Key)).ToList();
        return db.Write(tx =>
        {
            var ids = new List<(string Key, long Id)>();
            var made = new List<AutoProposal>();
            // Gleichzeitige Läufe (Doppelklick, zwei Personen, Rhythmus): erst in der Schreib-Transaktion prüfen, was schon da ist.
            if (tx.Scalar("SELECT status FROM releases WHERE id=$a AND archived_at=''", releaseId) is not string st || st == Statuses.Approved) return ids;
            foreach (var p in chosen)
            {
                if (Limits.Check(p.Entry) is not null) continue;
                var origin = Cut(p.Source + " · " + p.Detail, 500);
                if (tx.Scalar("SELECT 1 FROM entries WHERE release_id=$a AND (origin=$b OR ($c<>'' AND reference=$c))", releaseId, origin, p.Entry.Reference ?? "") is not null) continue;
                var id = EntryApi.Create(tx, releaseId, p.Entry, User, $"Release #{releaseId}, Autopilot: {p.Detail}");
                if (id is null) continue;
                tx.Exec("UPDATE entries SET origin=$a WHERE id=$b", origin, id.Value);
                // Neue Version: Applikation mit dem Release verknüpfen und beim Kunden als eingeplant vermerken.
                if (p.Kind == "rollout" && Rollouts.ParseKey(p.Key) is { } rk
                    && tx.Scalar("SELECT 1 FROM applications WHERE id=$a", rk.AppId) is not null)
                {
                    tx.InsertIgnore("release_apps", ["release_id", "app_id"], ["release_id", "app_id"], releaseId, rk.AppId);
                    tx.Exec("UPDATE release_apps SET new_version=$a WHERE release_id=$b AND app_id=$c AND new_version=''", rk.Version.Trim(), releaseId, rk.AppId);
                    Rollouts.Decide(tx, rk.AppId, rk.Version, Rollouts.Planned, releaseId, "", user);
                }
                ids.Add((p.Key, id.Value));
                made.Add(p);
            }
            tx.Exec("UPDATE releases SET autopilot=$a WHERE id=$b", DateTime.UtcNow.ToString("o"), releaseId);
            tx.Audit(user, "Autopilot: Entwurf zusammengestellt", $"Release #{releaseId}, Zeitfenster {plan.From} bis {plan.To}: {ids.Count} Vorschläge übernommen"
                + (ids.Count > 0 ? " (" + string.Join(", ", made.GroupBy(p => p.Source).Select(g => $"{g.Count()} {g.Key}")) + ")" : "") + ", alle warten auf Bestätigung");
            return ids;
        });
    }

    // ---------- Rhythmus ----------

    public sealed record RhythmRun(string Customer, long ReleaseId, string Planned, int Entries);

    /// <summary>
    /// Legt Releases nach dem Rhythmus der Kundenkartei an: sobald der nächste Termin höchstens «Vorlauf» Tage entfernt ist und
    /// für diesen Tag noch kein Release des Kunden besteht. Jeder Termin wird nur einmal angelegt, auch wenn das Release später
    /// gelöscht wird. Danach stellt der Autopilot den Entwurf zusammen.
    /// </summary>
    public static List<RhythmRun> RunRhythms(Db db, DateOnly today, Action<string, Exception>? onError = null)
    {
        var done = new List<RhythmRun>();
        foreach (var c in Customers.All(db).Where(c => c.HasRhythm))
        {
            // Alle Termine innerhalb des Vorlaufs, auch mehrere bei langem Vorlauf. Ein Fehler bei einem Kunden hält die anderen nicht auf.
            try
            {
                for (var from = today; Customers.NextDate(c, from) is { } day && day.DayNumber - today.DayNumber <= c.RhythmLead; from = day.AddDays(1))
                    if (RunRhythm(db, c, day) is { } run) done.Add(run);
            }
            catch (Exception e) when (onError is not null) { onError(c.Name, e); }
        }
        return done;
    }

    private static RhythmRun? RunRhythm(Db db, Customer c, DateOnly day)
    {
        {
            var iso = day.ToString("yyyy-MM-dd");
            var mark = $"rhythm:{c.Id}:{iso}";
            var rid = db.Write(tx =>
            {
                if (tx.Scalar("SELECT 1 FROM settings WHERE key=$a", mark) is not null) return 0L;
                tx.Exec("INSERT INTO settings(key, value) VALUES($a,$b)", mark, DateTime.UtcNow.ToString("o"));
                if (tx.Scalar("SELECT 1 FROM releases WHERE lower(customer)=lower($a) AND planned=$b", c.Name, iso) is not null) return 0L;
                var name = ReleaseName(c, day);
                var id = tx.Insert("INSERT INTO releases(name, customer, version, status, planned, announce) VALUES($a,$b,'v0.1','Entwurf',$c,$d)", name, c.Name, iso, c.Announce);
                var apps = tx.Read("SELECT id FROM applications WHERE recurring=1 AND status='Aktiv' AND customer=$a", x => x.GetInt64(0), c.Name);
                foreach (var a in apps) tx.Exec("INSERT INTO release_apps(release_id, app_id) VALUES($a,$b)", id, a);
                var contacts = AddContacts(tx, id, c);
                tx.Audit(User, "Release vom Rhythmus angelegt", $"#{id} {name}, Kunde {c.Name}, Einführung {iso} ({Customers.RhythmText(c)})"
                    + (apps.Count > 0 ? $", {apps.Count} Applikationen «Immer dabei»" : "") + (contacts > 0 ? $", {contacts} Empfänger aus der Kundenkartei" : ""));
                return id;
            });
            if (rid == 0) return null;
            // Das Release steht schon (der Termin wird nie zweimal angelegt): ein Fehler beim Zusammenstellen darf es nicht verschweigen.
            try { return new(c.Name, rid, iso, Apply(db, rid, null, User).Count); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                db.Write(tx => { tx.Audit(User, "Autopilot fehlgeschlagen", $"Release #{rid}, Kunde {c.Name}: {Cut(e.Message, 300)}. Vorschläge im Cockpit von Hand übernehmen."); return 0; });
                return new(c.Name, rid, iso, 0);
            }
        }
    }

    public static string ReleaseName(Customer c, DateOnly day)
    {
        var shortName = c.ShortName.Length > 0 ? c.ShortName : Regex.Replace(c.Name.Trim(), @"\s+(AG|SA|GmbH|AG\.)$", "", RegexOptions.IgnoreCase);
        return Cut($"{shortName} {day:yyyy.MM.dd}", Limits.Name);
    }

    /// <summary>Kontakte der Kundenkartei als Empfänger, sofern das Release noch keine hat. Gibt die Anzahl zurück.</summary>
    public static int AddContacts(Db.Tx tx, long releaseId, Customer? c)
    {
        if (c is null || (long)tx.Scalar("SELECT COUNT(*) FROM recipients WHERE release_id=$a", releaseId)! > 0) return 0;
        var contacts = tx.Read("SELECT name, email, audience FROM customer_contacts WHERE customer_id=$a ORDER BY id", x => (x.GetString(0), x.GetString(1), x.GetString(2)), c.Id);
        foreach (var (n, e, a) in contacts) tx.Exec("INSERT INTO recipients(release_id, name, email, audience) VALUES($a,$b,$c,$d)", releaseId, n, e, a);
        return contacts.Count;
    }
}

/// <summary>Legt einmal pro Stunde Releases nach dem Rhythmus der Kundenkartei an.</summary>
public sealed class RhythmScheduler(Db db, ILogger<RhythmScheduler> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try
            {
                foreach (var run in Autopilot.RunRhythms(db, DateOnly.FromDateTime(DateTime.Now), (name, e) => log.LogError(e, "Rhythmus für {Kunde} fehlgeschlagen", name)))
                    log.LogInformation("Rhythmus: Release #{Id} für {Customer} am {Planned} angelegt, {Entries} Vorschläge", run.ReleaseId, run.Customer, run.Planned, run.Entries);
            }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "Rhythmus fehlgeschlagen"); }
        } while (await timer.WaitForNextTickAsync(stop));
    }
}
