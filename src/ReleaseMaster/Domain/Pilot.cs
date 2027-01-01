using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ReleaseMaster.Api;
using ReleaseMaster.Auth;

namespace ReleaseMaster.Domain;

// Der Autopilot arbeitet still mit: Er zeigt im Cockpit, was neu ist (mit Begründung), was bis zum Go fehlt (mit Lösung),
// was aus der eigenen Geschichte riskant ist, was nach dem Go-Live auffällt, und fasst die Woche zusammen. Alles nach
// festen Regeln auf diesem Server, ohne Sprachmodell. Gespeichert wird nur, was eine Person entschieden hat.
//
// Ablage: Tabelle settings mit eigenem Präfix «Pilot:», damit SQLite und SQL Server ohne neue Schemaversion auskommen.
// Die Schlüssel sind kurz (Prüfwerte statt Namen); was angezeigt wird, steht im JSON-Wert.

/// <summary>Kleine Hilfen für die Ablage des Autopiloten in settings.</summary>
public static class PilotStore
{
    public const string Prefix = "Pilot:";
    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Kurzer, stabiler Prüfwert eines Namens (Gross/klein und Leerzeichen am Rand egal).</summary>
    public static string H(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s.Trim().ToLowerInvariant())))[..16].ToLowerInvariant();

    public static List<(string Key, string Value)> Read(Db db, string prefix) =>
        db.Query("SELECT key, value FROM settings WHERE substring(key, 1, $a)=$b", x => (x.GetString(0), x.GetString(1)), prefix.Length, prefix);

    public static List<(string Key, string Value)> Read(Db.Tx tx, string prefix) =>
        tx.Read("SELECT key, value FROM settings WHERE substring(key, 1, $a)=$b", x => (x.GetString(0), x.GetString(1)), prefix.Length, prefix);

    public static T? Parse<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json, Json); }
        catch (JsonException) { return null; }
    }

    public static void Put(Db.Tx tx, string key, object value) => tx.SetSetting(key, JsonSerializer.Serialize(value, Json));

    public static string Cut(string? s, int max) { s = (s ?? "").Trim(); return s.Length > max ? s[..max] + " …" : s; }

    /// <summary>Applikationen aus dem Feld «Betroffene Systeme».</summary>
    public static IEnumerable<string> AppsIn(string impact) =>
        impact.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(x => x.Length > 0);
}

// ---------- 1 und 7: Vorschläge im Cockpit, «Nicht dabei» und was der Autopilot gelernt hat ----------

/// <summary>Was eine Person mit einem Vorschlag gemacht hat, und seit wann der Autopilot ihn kennt.</summary>
public sealed record PilotMark(string K, string First, string Decision = "", string By = "", string At = "", string Title = "");

/// <summary>Ein offener Vorschlag im Cockpit. Why ist die Begründung aus der Quelle; Never: lässt sich für den Kunden abschalten.</summary>
public sealed record PilotItem(string Key, string Kind, string Source, string Title, string Why, string[] Open, bool New, string FirstSeen, string? Never);

public sealed record PilotInbox(List<PilotItem> Items, List<PilotMark> Skipped, List<string> Notes, int Learned, string From, string To);

public static class PilotInboxes
{
    public const int NewHours = 24;

    private static string MarkPrefix(long rid) => $"{PilotStore.Prefix}m:{rid}:";
    private static string MarkKey(long rid, string key) => MarkPrefix(rid) + PilotStore.H(key);

    public static Dictionary<string, PilotMark> Marks(Db db, long rid) => PilotStore.Read(db, MarkPrefix(rid))
        .Select(x => PilotStore.Parse<PilotMark>(x.Value)).Where(m => m is not null).GroupBy(m => m!.K).ToDictionary(g => g.Key, g => g.First()!);

    /// <summary>Offene Vorschläge für das Cockpit. Null im einfachen Modus und für freigegebene oder archivierte Releases.</summary>
    public static PilotInbox? For(Db db, ReleaseRow r, DateTime nowUtc)
    {
        if (Workflow.IsSimple(db) || r.Status == Statuses.Approved) return null;
        if (db.Query("SELECT archived_at FROM releases WHERE id=$a", x => x.GetString(0), r.Id).FirstOrDefault() is not { Length: 0 }) return null;
        var plan = Autopilot.Plan(db, r.Id);
        var marks = Marks(db, r.Id);
        var items = new List<PilotItem>();
        var skipped = new List<PilotMark>();
        foreach (var p in plan.Proposals)
        {
            marks.TryGetValue(p.Key, out var m);
            if (m is { Decision: "skip" }) { skipped.Add(m with { Title = p.Title }); continue; }
            // «take» blendet nicht aus: der Plan lässt Vorschläge mit Eintrag ohnehin weg. Taucht einer wieder auf, wurde der Eintrag gelöscht.
            var first = m?.First ?? "";
            var isNew = m is null || (m.Decision != "take" && (!DateTime.TryParse(first, null, System.Globalization.DateTimeStyles.RoundtripKind, out var f) || (nowUtc - f.ToUniversalTime()).TotalHours < NewHours));
            items.Add(new(p.Key, p.Kind, p.Source, p.Title, p.Detail, p.Open, isNew, first, PilotLearn.Subject(p)?.Label));
        }
        return new(items.OrderByDescending(i => i.New).ToList(), skipped, plan.Notes, PilotLearn.Count(db, r.Customer), plan.From, plan.To);
    }

    /// <summary>Merkt sich für alle offenen Releases, seit wann es welchen Vorschlag gibt (für «Neu seit gestern»). Stündlich.
    /// Räumt Marken gelöschter Releases auf. Gibt die Zahl neuer Vorschläge zurück.</summary>
    public static int ScanAll(Db db, DateTime nowUtc)
    {
        if (Workflow.IsSimple(db)) return 0;
        var open = db.Query("SELECT id FROM releases WHERE archived_at='' AND status<>$a", x => x.GetInt64(0), Statuses.Approved);
        var found = 0;
        foreach (var rid in open)
        {
            AutoPlan plan;
            try { plan = Autopilot.Plan(db, rid); }
            catch (Exception ex) { Console.Error.WriteLine($"Autopilot: Release {rid} übersprungen: {ex.Message}"); continue; }
            var marks = Marks(db, rid);
            var fresh = plan.Proposals.Where(p => !marks.ContainsKey(p.Key)).ToList();
            if (fresh.Count == 0) continue;
            db.Write(tx =>
            {
                foreach (var p in fresh)
                    if (tx.Scalar("SELECT 1 FROM settings WHERE key=$a", MarkKey(rid, p.Key)) is null)
                        PilotStore.Put(tx, MarkKey(rid, p.Key), new PilotMark(p.Key, nowUtc.ToString("o")));
                return 0;
            });
            found += fresh.Count;
        }
        // Marken von Releases, die es nicht mehr gibt.
        db.Write(tx =>
        {
            var known = tx.Read("SELECT id FROM releases", x => x.GetInt64(0)).ToHashSet();
            foreach (var kind in new[] { "m:", "h:" })
                foreach (var k in PilotStore.Read(tx, PilotStore.Prefix + kind).Select(x => x.Key).ToList())
                    if (long.TryParse(k.Split(':')[2], out var id) && !known.Contains(id)) tx.Exec("DELETE FROM settings WHERE key=$a", k);
            return 0;
        });
        return found;
    }

    /// <summary>Übernimmt Vorschläge ins Release. Wer im Cockpit mit Quelle und Begründung vor Augen «Übernehmen» klickt,
    /// bestätigt damit den Vorschlag: der Eintrag braucht keinen zweiten Durchgang im Stapel, aber wie jeder Eintrag die Prüfung.</summary>
    public static List<long> Take(Db db, long rid, IReadOnlyCollection<string> keys, string user)
    {
        var made = Autopilot.ApplyKeys(db, rid, keys, user);
        var ids = made.Select(x => x.Id).ToList();
        // Bestätigen heisst: diesen einen Vorschlag mit Quelle gesehen. «Alle übernehmen» legt nur an; bestätigt wird im Stapel.
        if (keys.Count != 1) { db.Write(tx => { foreach (var (k, _) in made) Decide(tx, rid, k, "take", user); return 0; }); return ids; }
        db.Write(tx =>
        {
            var now = AppClock.UtcNow.ToString("o");
            foreach (var id in ids)
            {
                if (tx.Exec("UPDATE entries SET confirmed_by=$a, confirmed_at=$b, rev=rev+1 WHERE id=$c AND confirmed_at=''", user, now, id) == 0) continue;
                tx.InsertIgnore("authors", ["release_id", "entry_id", "user"], ["release_id", "entry_id", "user"], rid, id, user);
                EntryApi.Snapshot(tx, id, user);
                var origin = tx.Scalar("SELECT origin FROM entries WHERE id=$a", id) as string ?? "";
                tx.Audit(user, "Vorschlag des Autopiloten übernommen und bestätigt", $"Eintrag #{id} im Cockpit, Quelle: {origin}");
            }
            foreach (var (k, _) in made) Decide(tx, rid, k, "take", user);
            return 0;
        });
        return ids;
    }

    private static void Decide(Db.Tx tx, long rid, string key, string decision, string user, string title = "")
    {
        var mk = MarkKey(rid, key);
        var cur = tx.Scalar("SELECT value FROM settings WHERE key=$a", mk) is string v ? PilotStore.Parse<PilotMark>(v) : null;
        PilotStore.Put(tx, mk, new PilotMark(key, cur?.First ?? AppClock.UtcNow.ToString("o"), decision, decision.Length > 0 ? user : "", decision.Length > 0 ? AppClock.UtcNow.ToString("o") : "",
            title.Length > 0 ? title : cur?.Title ?? ""));
    }

    /// <summary>«Nicht dabei»: für dieses Release ausblenden; mit <paramref name="never"/> für den Kunden nie mehr vorschlagen
    /// (nur bei Vorschlägen, die sich dafür eignen). False, wenn es den Vorschlag nicht gibt.</summary>
    public static bool? Skip(Db db, ReleaseRow r, string key, bool never, string user)
    {
        var p = Autopilot.Plan(db, r.Id).Proposals.FirstOrDefault(x => x.Key == key);
        if (p is null) return null;
        var subject = never && r.Customer.Trim().Length > 0 ? PilotLearn.Subject(p) : null;
        db.Write(tx =>
        {
            Decide(tx, r.Id, key, "skip", user, p.Title);
            if (subject is not null && r.Customer.Trim().Length > 0) PilotLearn.Never(tx, r.Customer, subject.Value, user);
            tx.Audit(user, "Vorschlag des Autopiloten ausgelassen", $"Release #{r.Id}: «{p.Title}» ({p.Source})"
                + (subject is not null && r.Customer.Trim().Length > 0 ? $"; für {r.Customer} nie mehr: {subject.Value.Label}" : ""));
            return 0;
        });
        return subject is not null;
    }

    /// <summary>Ausgelassenen Vorschlag wieder zeigen.</summary>
    public static void Restore(Db db, long rid, string key, string user) => db.Write(tx =>
    {
        if (tx.Scalar("SELECT value FROM settings WHERE key=$a", MarkKey(rid, key)) is not string v || PilotStore.Parse<PilotMark>(v) is not { Decision: "skip" } m) return 0;
        Decide(tx, rid, key, "", user);
        tx.Audit(user, "Vorschlag des Autopiloten wieder gezeigt", $"Release #{rid}: «{m.Title}»");
        return 0;
    });
}

/// <summary>Eine Regel, die eine Person dem Autopiloten beigebracht hat.</summary>
public sealed record PilotRule(string C, string Kind, string Subject, string Label, string Value, string By, string At);

/// <summary>Was der Autopilot pro Kunde gelernt hat: Quellen, die er nie mehr vorschlagen soll, und korrigierte Felder pro Applikation.</summary>
public static class PilotLearn
{
    /// <summary>Felder, die der Autopilot aus Korrekturen lernt. Testnachweis und Rollback gelten nur für die eine Änderung: nie.</summary>
    public static readonly (string Field, string Label)[] Fields = [("category", "Art"), ("impactLevel", "Auswirkung"), ("downtime", "Unterbrechung"), ("owner", "Verantwortlich")];

    private static string Prefix(string customer) => $"{PilotStore.Prefix}r:{PilotStore.H(customer)}:";

    /// <summary>Wofür «Nie mehr für diesen Kunden» angeboten wird: Windows-Updates aus dem Inventar und Versionswechsel einer
    /// Applikation aus dem Inventar (z. B. ein Browser, der sich selbst aktualisiert). Changes und Incidents sind immer einmalig.</summary>
    public static (string Id, string Label)? Subject(AutoProposal p)
    {
        if (p.Kind != "inventory") return null;
        if (p.Key.StartsWith("kb:", StringComparison.Ordinal)) return ("kb", "Windows-Updates aus dem Inventar");
        var parts = p.Key.Split(':');
        return parts.Length >= 2 && parts[0] == "ver" && long.TryParse(parts[1], out var app)
            ? ($"ver:{app}", $"Versionswechsel von {(p.Entry.Impact is { Length: > 0 } n ? n : "dieser Applikation")} aus dem Inventar") : null;
    }

    public static void Never(Db.Tx tx, string customer, (string Id, string Label) subject, string user) =>
        PilotStore.Put(tx, Prefix(customer) + "n:" + subject.Id, new PilotRule(customer.Trim(), "never", subject.Id, subject.Label, "", user, AppClock.UtcNow.ToString("o")));

    /// <summary>Kunde umbenannt: Die Regeln ziehen unter den neuen Namen um (gleiche Schreibweise ohne Gross/klein: nichts zu tun).</summary>
    public static void Rename(Db.Tx tx, string from, string to)
    {
        string a = Prefix(from), b = Prefix(to);
        if (a == b) return;
        foreach (var (key, value) in PilotStore.Read(tx, a))
        {
            tx.Exec("DELETE FROM settings WHERE key=$a", key);
            if (PilotStore.Parse<PilotRule>(value) is { } r) PilotStore.Put(tx, b + key[a.Length..], r with { C = to.Trim() });
        }
    }

    public static List<(string Key, PilotRule Rule)> Rules(Db db, string customer) => customer.Trim().Length == 0 ? [] : PilotStore.Read(db, Prefix(customer))
        .Select(x => (x.Key, Rule: PilotStore.Parse<PilotRule>(x.Value))).Where(x => x.Rule is not null).Select(x => (x.Key, x.Rule!)).OrderBy(x => x.Item2.At).ToList();

    public static int Count(Db db, string customer) => Rules(db, customer).Count;

    /// <summary>Text einer Regel für die Oberfläche.</summary>
    public static string Text(PilotRule r) => r.Kind == "never" ? $"Nie mehr vorschlagen: {r.Label}"
        : $"{r.Subject}: {Fields.FirstOrDefault(f => f.Field == r.Label).Label ?? r.Label} «{r.Value}»";

    /// <summary>Regel vergessen. Nur Regeln dieses Kunden; andere Einstellungen bleiben unberührt.</summary>
    public static bool Forget(Db db, string customer, string key, string user) => customer.Trim().Length > 0 && key.StartsWith(Prefix(customer), StringComparison.Ordinal) && db.Write(tx =>
    {
        if (tx.Scalar("SELECT value FROM settings WHERE key=$a", key) is not string v || PilotStore.Parse<PilotRule>(v) is not { } r) return false;
        tx.Exec("DELETE FROM settings WHERE key=$a", key);
        tx.Audit(user, "Autopilot: Gelerntes vergessen", $"Kunde {customer.Trim()}: {Text(r)}");
        return true;
    });

    /// <summary>Wendet das Gelernte auf die Vorschläge an: Regeln «Nie mehr» blenden aus, Korrekturen setzen Felder.</summary>
    public static void ApplyTo(Db db, string customer, List<AutoProposal> list, List<string> notes)
    {
        var rules = Rules(db, customer).Select(x => x.Rule).ToList();
        if (rules.Count == 0) return;
        var never = rules.Where(r => r.Kind == "never").Select(r => r.Subject).ToHashSet();
        var hidden = list.RemoveAll(p => Subject(p) is { } s && never.Contains(s.Id));
        if (hidden > 0) notes.Add(hidden == 1 ? "1 Vorschlag fehlt, weil Sie ihn für diesen Kunden abgeschaltet haben." : $"{hidden} Vorschläge fehlen, weil Sie sie für diesen Kunden abgeschaltet haben.");
        var learned = rules.Where(r => r.Kind == "field").GroupBy(r => r.Subject, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.GroupBy(r => r.Label).ToDictionary(x => x.Key, x => x.OrderBy(r => r.At).Last().Value), StringComparer.OrdinalIgnoreCase);
        if (learned.Count == 0) return;
        for (var i = 0; i < list.Count; i++)
        {
            var p = list[i];
            var apps = PilotStore.AppsIn(p.Entry.Impact ?? "").ToList();
            if (apps.Count != 1 || !learned.ContainsKey(apps[0])) continue;
            var app = apps[0];
            var e = p.Entry;
            var used = new List<string>();
            foreach (var (field, value) in learned[app])
            {
                var next = field switch
                {
                    "category" => e with { Category = value }, "impactLevel" => e with { ImpactLevel = value },
                    "downtime" => e with { Downtime = value }, "owner" => e with { Owner = value }, _ => e,
                };
                // Gelernt wurde aus einer gültigen Eingabe; passt sie nicht mehr zu den heutigen Listen, gilt sie nicht.
                if (ReferenceEquals(next, e) || Limits.Check(next) is not null || Value(e, field) == value) continue;
                e = next;
                used.Add($"{Fields.First(f => f.Field == field).Label} «{value}»");
            }
            if (used.Count > 0) list[i] = p with { Entry = e, Detail = p.Detail + " · gelernt: " + string.Join(", ", used), Open = Autopilot.Open(e) };
        }
    }

    private static string Value(EntryIn e, string field) => field switch
    {
        "category" => e.Category ?? "", "impactLevel" => e.ImpactLevel ?? "", "downtime" => e.Downtime ?? "", "owner" => e.Owner ?? "", _ => "",
    };

    private static string Value(Entry e, string field) => field switch
    {
        "category" => e.Category, "impactLevel" => e.ImpactLevel, "downtime" => e.Downtime, "owner" => e.Owner, _ => "",
    };

    /// <summary>Merkt sich, was eine Person an einem Vorschlag des Autopiloten geändert hat, pro Kunde und Applikation.
    /// Nächstes Mal schlägt der Autopilot es so vor. Steht im Audit-Trail.</summary>
    public const int LearnHours = 24;

    public static void LearnFromEdit(Db.Tx tx, Entry cur, EntryIn next, string user)
    {
        // Nur Korrekturen am Vorschlag selbst: solange er unbestätigt ist, beim Speichern, das ihn bestätigt,
        // oder kurz nach «Übernehmen» im Cockpit (bis 24 Stunden). Spätere Änderungen gelten nur für dieses Release.
        var fresh = DateTime.TryParse(cur.ConfirmedAt, null, System.Globalization.DateTimeStyles.RoundtripKind, out var at) && (AppClock.UtcNow - at.ToUniversalTime()).TotalHours < LearnHours;
        if (cur.Origin.Length == 0 || !(cur.Unconfirmed || next.Confirm == true || fresh)) return;
        var customer = tx.Scalar("SELECT customer FROM releases WHERE id=$a", cur.ReleaseId) as string ?? "";
        var apps = PilotStore.AppsIn(next.Impact ?? cur.Impact).ToList();
        if (customer.Trim().Length == 0 || apps.Count != 1 || apps[0].Length < 2) return;
        var app = apps[0];
        var after = new Dictionary<string, string?>
        {
            ["category"] = next.Category, ["impactLevel"] = next.ImpactLevel, ["downtime"] = next.Downtime, ["owner"] = next.Owner?.Trim(),
        };
        var learned = new List<string>();
        foreach (var (field, label) in Fields)
        {
            var v = after[field];
            if (string.IsNullOrEmpty(v) || v == Value(cur, field)) continue;
            PilotStore.Put(tx, $"{Prefix(customer)}f:{PilotStore.H(app)}:{field}", new PilotRule(customer.Trim(), "field", app, field, v, user, AppClock.UtcNow.ToString("o")));
            learned.Add($"{label} «{v}»");
        }
        if (learned.Count > 0)
            tx.Audit(user, "Autopilot hat gelernt", $"Kunde {customer.Trim()}, {app}: {string.Join(", ", learned)} (aus Eintrag #{cur.Id})");
    }
}

// ---------- 2: Bis Go fehlt noch ----------

/// <summary>Was ein Klick auf die Lösung tut: zu einer Seite springen oder die gewohnten Schnittstellen aufrufen
/// (ihre Rechte und ihr Audit gelten unverändert).</summary>
public sealed record GoFix(string Label, string? Href = null, List<TipCall>? Calls = null, string? Done = null);

/// <summary>Ein Punkt bis zum Go. Blocking: ein Gate ist offen; sonst ein Hinweis, der das Go nicht aufhält.</summary>
public sealed record GoItem(string Id, string Title, string How, bool Blocking, GoFix? Fix);

public static class GoList
{
    /// <summary>Felder, die «Übernehmen» aus den Vorschlägen (Heat, Applikationsliste) direkt füllen darf.</summary>
    public static readonly Dictionary<string, string> FillColumns = new()
    {
        ["owner"] = "owner", ["testEvidence"] = "test_evidence", ["rollback"] = "rollback", ["category"] = "category",
        ["impactLevel"] = "impact_level", ["downtime"] = "downtime", ["impact"] = "impact", ["description"] = "description",
    };

    private static readonly Dictionary<string, string> GapField = new()
    {
        [Completeness.Owner] = "owner", [Completeness.Test] = "testEvidence", [Completeness.Rollback] = "rollback",
    };

    public static Dictionary<string, string> Fields(Entry e) => new()
    {
        ["title"] = e.Title, ["description"] = e.Description, ["category"] = e.Category, ["reference"] = e.Reference, ["owner"] = e.Owner,
        ["testEvidence"] = e.TestEvidence, ["rollback"] = e.Rollback, ["impactLevel"] = e.ImpactLevel, ["downtime"] = e.Downtime, ["impact"] = e.Impact,
    };

    private static string T(Entry e) => "«" + (e.Title.Length > 0 ? e.Title : "ohne Titel") + "»";
    private static string Bei(List<Entry> list) => list.Count == 1 ? "bei " + T(list[0]) : $"bei {list.Count} Einträgen";

    public static List<GoItem> For(Db db, IConfiguration cfg, ReleaseRow r, List<Entry> entries, Gate[] gates, ClaimsPrincipal u, DateOnly today)
    {
        var list = new List<GoItem>();
        if (r.Status == Statuses.Approved) return list;
        var author = u.IsInRole(Roles.Author);
        var reviewer = u.IsInRole(Roles.Reviewer) || u.IsInRole(Roles.Approver);
        var simple = Workflow.IsSimple(db);
        var board = simple ? $"#/release/{r.Id}" : $"#/board/{r.Id}";
        bool Open(string id) => gates.Any(g => g.Id == id && g.Active && !g.Ok);

        if (entries.Count == 0)
        {
            list.Add(new("leer", "Das Release hat noch keine Einträge", "Der Autopilot schlägt oben vor, was dazugehört. Oder einen Eintrag von Hand anlegen.", true,
                author ? new("Eintrag anlegen", board) : null));
            return list;
        }

        // Vorschläge des Autopiloten, die noch niemand bestätigt hat.
        var unconfirmed = entries.Where(e => e.Unconfirmed).ToList();
        if (unconfirmed.Count > 0)
            list.Add(new("bestaetigen", unconfirmed.Count == 1 ? "1 Vorschlag des Autopiloten ist nicht bestätigt" : $"{unconfirmed.Count} Vorschläge des Autopiloten sind nicht bestätigt",
                "Ein Klick pro Eintrag im Stapel «Nur bestätigen».", true, author ? new("Bestätigen", $"#/bestaetigen/{r.Id}") : null));

        // Pflichtfelder: pro Lücke eine Zeile. Gibt es einen Vorschlag aus Heat oder der Applikationsliste, füllt ein Klick alle.
        foreach (var gap in new[] { Completeness.Owner, Completeness.Test, Completeness.Rollback, Completeness.Ticket })
        {
            var missing = entries.Where(e => Completeness.Gaps(e).Contains(gap)).ToList();
            if (missing.Count == 0) continue;
            var fill = new List<(Entry E, FieldProposal P)>();
            if (author && GapField.TryGetValue(gap, out var field))
                foreach (var e in missing)
                    if (Prefill.ForEntry(db, e.Id, r.Id, Fields(e)).FirstOrDefault(p => p.Field == field) is { } p) fill.Add((e, p));
            // Testnachweis und Rollback gelten nur für die eine Änderung: nur einzeln mit sichtbarem Wert übernehmen.
            if ((gap == Completeness.Test || gap == Completeness.Rollback) && fill.Count > 1) fill = fill.Take(1).ToList();
            GoFix? fix = fill.Count > 0
                ? new(fill.Count == 1 ? "Übernehmen" : $"{fill.Count} übernehmen", null,
                    fill.Select(x => new TipCall("POST", $"/api/entries/{x.E.Id}/fill", new() { ["field"] = x.P.Field })).ToList(),
                    fill.Count == 1 ? $"{gap} übernommen." : $"{gap} bei {fill.Count} Einträgen übernommen.")
                : author ? new("Ergänzen", $"#/eintrag/{missing[0].Id}") : null;
            var how = fill.Count > 0 ? $"Vorschlag{(missing.Count > 1 ? " für " + T(fill[0].E) : "")}: «{PilotStore.Cut(fill[0].P.Value, 80)}» ({fill[0].P.From})" + (fill.Count > 1 ? $" und {fill.Count - 1} weitere" : "")
                + (fill.Count < missing.Count ? $". {missing.Count - fill.Count} ohne Vorschlag, bitte im Eintrag ergänzen." : "")
                : gap == Completeness.Test || gap == Completeness.Rollback ? "Gilt nur für diese Änderung, darum nie aus früheren Releases. Im Eintrag ergänzen."
                : "Im Eintrag ergänzen.";
            list.Add(new("gap:" + gap, $"{gap} fehlt {Bei(missing)}", how, true, fix));
        }

        // Hohes Risiko ohne getesteten Rollback.
        var untested = entries.Where(e => e.Risk == "Hoch" && e.Rollback.Length > 0 && e.Rollback != "Getestet").ToList();
        if (untested.Count > 0)
            list.Add(new("rollback", $"Rollback nicht getestet {Bei(untested)}", "Bei hohem Risiko muss der Rollback getestet sein, sonst gibt es kein Go.", true,
                author ? new("Eintrag öffnen", $"#/eintrag/{untested[0].Id}") : null));

        // Texte für Fachbereich und Management.
        var noText = entries.Where(e => string.IsNullOrWhiteSpace(e.TextBusiness) || (Gates.InManagementView(e) && string.IsNullOrWhiteSpace(e.TextMgmt))).ToList();
        if (noText.Count > 0 && !simple)
            list.Add(new("texte", $"Fach- oder Management-Text fehlt {Bei(noText)}", "Die Bank liest den Fachtext. Im Eintrag hilft der Assistent beim Formulieren.", true,
                author ? new("Text schreiben", $"#/eintrag/{noText[0].Id}") : null));

        if (!simple)
        {
            // Vollständige Entwürfe gehen mit einem Klick in die Prüfung.
            var drafts = entries.Where(e => e.Status == Statuses.Draft && !e.Unconfirmed && Completeness.Gaps(e).Length == 0).ToList();
            if (drafts.Count > 0)
                list.Add(new("einreichen", drafts.Count == 1 ? $"{T(drafts[0])} ist vollständig, aber noch nicht zur Prüfung gegeben" : $"{drafts.Count} vollständige Einträge sind noch nicht zur Prüfung gegeben",
                    "Danach prüft eine zweite Person (Vier-Augen).", true,
                    author ? new(drafts.Count == 1 ? "Zur Prüfung geben" : "Alle zur Prüfung geben", null,
                        drafts.Select(e => new TipCall("POST", $"/api/entries/{e.Id}/move", new() { ["status"] = Statuses.Review })).ToList(),
                        drafts.Count == 1 ? "Zur Prüfung gegeben." : $"{drafts.Count} Einträge zur Prüfung gegeben.") : null));

            var inReview = entries.Where(e => e.Status == Statuses.Review && Completeness.Gaps(e).Length == 0).ToList();
            if (inReview.Count > 0)
                list.Add(new("pruefen", inReview.Count == 1 ? $"{T(inReview[0])} wartet auf die Prüfung" : $"{inReview.Count} Einträge warten auf die Prüfung",
                    reviewer ? "Prüfen und freigeben auf dem Board." : "Eine zweite Person mit der Rolle Prüfer gibt sie frei.", true,
                    reviewer ? new("Jetzt prüfen", board) : null));
        }

        // Einführungsdatum und Freeze.
        if (!DateOnly.TryParseExact(r.Planned, "yyyy-MM-dd", out var day))
            list.Add(new("datum", "Das Einführungsdatum fehlt", "Ohne Datum lassen sich Freeze-Fenster und Wartungstage nicht prüfen.", true, null));
        else if (Open("freeze"))
        {
            var freezes = CockpitApi.Freezes(db, r.Customer);
            var next = day >= today ? Tips.NextFreeDay(day, freezes, CalendarApi.MaintenanceDays(db, cfg)) : null;
            list.Add(new("freeze", $"Einführung am {day:dd.MM.} liegt im Freeze «{Tips.FreezeAt(freezes, r.Planned)}»",
                next is { } n ? $"Nächster freier Wartungstag: {Tips.DayName(n)}, {n:dd.MM.yyyy}. Sonst braucht es eine Ausnahme-Freigabe." : "Braucht eine Ausnahme-Freigabe.", true,
                author && next is { } nd ? new($"Auf {nd:dd.MM.} verschieben", null,
                    [new TipCall("PUT", $"/api/releases/{r.Id}/planned", new() { ["planned"] = nd.ToString("yyyy-MM-dd") })], $"Einführung auf {nd:dd.MM.yyyy} verschoben.")
                : new("Kalender", "#/kalender/" + day.ToString("yyyy-MM"))));
        }

        // CAB-Genehmigung aus Heat.
        if (Open("heat") && gates.First(g => g.Id == "heat") is { } heat)
        {
            var stale = heat.Detail.Contains("älter als 24 Stunden") || heat.Detail.Contains("Noch kein erfolgreicher Abgleich");
            list.Add(new("heat", "Changes sind nicht alle vom CAB genehmigt", PilotStore.Cut(heat.Detail, 300), true,
                stale && u.IsInRole(Roles.Admin) ? new("Jetzt abgleichen", null, [new TipCall("POST", "/api/heat/sync", null)], "Abgeglichen.") : new("Tickets ansehen", "#/heat")));
        }

        // Offener Incident, den ein Eintrag nennt (hält das Go nicht auf, sollte aber geklärt sein).
        var incidents = db.Query("SELECT number, status FROM heat_incidents", x => (x.GetString(0), x.GetString(1))).ToDictionary(x => x.Item1, x => x.Item2);
        var openInc = entries.SelectMany(e => HeatSettings.IncidentNumbers(e.Reference).Select(n => (n, e))).Where(x => incidents.TryGetValue(x.n, out var s) && Tips.IncidentOpen(s)).ToList();
        if (openInc.Count > 0)
            list.Add(new("incident", $"Incident {openInc[0].n} ist im Ticket-System noch offen", $"{T(openInc[0].e)} nennt ihn. Vor dem Go klären, ob er gelöst ist.", false,
                new("Eintrag öffnen", $"#/eintrag/{openInc[0].e.Id}")));

        // Vorankündigung: bald live, noch niemand informiert.
        if (!simple && day != default && day.DayNumber - today.DayNumber is > 0 and <= Tips.AnnounceDays)
        {
            var announce = db.Query("SELECT announce FROM releases WHERE id=$a", x => x.GetString(0), r.Id).FirstOrDefault() ?? "";
            var sent = db.Query("SELECT COUNT(*) FROM announcements WHERE release_id=$a", x => x.GetInt64(0), r.Id).Single();
            if (announce.Length == 0 && sent == 0)
                list.Add(new("vorankuendigung", "Die Kunden wissen noch nichts", $"Einführung in {day.DayNumber - today.DayNumber} Tagen. Die Vorankündigung verschickt die Mitteilung 7 und 1 Tag vorher von selbst.", false,
                    new("Einrichten", $"#/golive/{r.Id}")));
        }
        return list;
    }
}

// ---------- 8: Hypercare nach dem Go-Live ----------

public sealed record HcIncident(string Number, string Subject, string Status, string Opened, string App, bool Open);

/// <summary>Incidents zur gleichen Applikation kurz nach dem Go-Live. Active: das Fenster läuft gerade.</summary>
public sealed record HcState(bool Active, string From, string Until, List<HcIncident> Incidents, bool SuggestRollback);

public static class Hypercare
{
    public const int DefaultHours = 72, RollbackAt = 2;

    private sealed record Dismissed(string Number, string By, string At);
    private static string Prefix(long rid) => $"{PilotStore.Prefix}h:{rid}:";

    public sealed record Inc(string Number, string Status, string Subject, Dictionary<string, string> Extra, DateTimeOffset? Opened);

    /// <summary>Alle Incidents mit Eröffnungszeit; zwischengespeichert bis zur nächsten Änderung (TicketRows). Nicht verändern.</summary>
    public static List<Inc> Incidents(Db db) => TicketRows.Derived(db, "heat_incidents", "hypercare", rows => rows
        .Select(i => new Inc(i.Number, i.Status, i.Subject, i.Extra,
            i.Extra.Where(kv => Autopilot.OpenedCols.Any(c => kv.Key.Contains(c, StringComparison.OrdinalIgnoreCase))).Select(kv => Autopilot.ParseTime(kv.Value)).FirstOrDefault(t => t is not null)))
        .ToList());

    /// <summary>Applikationen eines Release: verknüpfte aus der Applikationsliste und die aus «Betroffene Systeme».</summary>
    public static List<string> AppsOf(Db db, long rid, IEnumerable<Entry> entries) =>
        db.Query("SELECT a.name FROM release_apps ra JOIN applications a ON a.id=ra.app_id WHERE ra.release_id=$a", x => x.GetString(0), rid)
            .Concat(entries.SelectMany(e => PilotStore.AppsIn(e.Impact))).Where(n => n.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Hypercare-Fenster: ab Ende des Go-Live (sonst Start, sonst Einführungstag), bis «Hypercare bis» oder 72 Stunden.
    /// Null vor dem Go-Live.</summary>
    /// <summary>Beginn eines Kalendertags in der eingestellten Zeitzone der App.</summary>
    public static DateTimeOffset DayStart(DateOnly d) => new(AppClock.ToUtc(d.ToDateTime(TimeOnly.MinValue)), TimeSpan.Zero);

    public static (DateTimeOffset From, DateTimeOffset Until)? Window(ReleaseRow r, LiveApi.State live)
    {
        var from = Autopilot.ParseTime(live.EndedAt) ?? Autopilot.ParseTime(live.StartedAt)
            ?? (DateOnly.TryParseExact(r.Planned, "yyyy-MM-dd", out var d) ? DayStart(d) : null);
        if (from is null || (r.Status != Statuses.Approved && live.Live.Length == 0)) return null;
        // «Hypercare bis 23.12.» meint den ganzen 23.12.: bei einem reinen Datum bis zum Ende dieses Tages.
        var end = DateOnly.TryParseExact(live.HypercareUntil.Trim(), "yyyy-MM-dd", out var day) ? DayStart(day.AddDays(1)).AddTicks(-1) : Autopilot.ParseTime(live.HypercareUntil);
        var until = end is { } u && u > from ? u : from.Value.AddHours(DefaultHours);
        return (from.Value, until);
    }

    /// <summary>Incidents im Fenster, die eine Applikation des Release nennen und zum Kunden passen. Ohne die, die eine Person gelöst hat.</summary>
    public static List<HcIncident> Matches(Db db, ReleaseRow r, (DateTimeOffset From, DateTimeOffset Until) w, List<string> apps, List<Inc> incidents, HashSet<string>? dismissed = null)
    {
        if (apps.Count == 0) return [];
        var customer = Customers.Find(db, r.Customer);
        var custApps = Autopilot.AppsOf(db, r.Customer);
        var list = new List<HcIncident>();
        foreach (var i in incidents)
        {
            if (i.Opened is not { } t || t < w.From || t > w.Until || dismissed?.Contains(i.Number) == true) continue;
            var hay = i.Subject + " " + string.Join(" ", i.Extra.Values);
            var app = apps.OrderByDescending(a => a.Length).FirstOrDefault(a => Verify.Mentions(hay, a));
            if (app is null || !Autopilot.MatchCustomer(r, customer, custApps, i.Extra, i.Subject).Ok) continue;
            list.Add(new(i.Number, i.Subject, i.Status, t.ToString("o"), app, Tips.IncidentOpen(i.Status)));
        }
        return list.OrderBy(x => x.Opened).ToList();
    }

    public static HashSet<string> DismissedOf(Db db, long rid) => PilotStore.Read(db, Prefix(rid)).Select(x => PilotStore.Parse<Dismissed>(x.Value)?.Number).OfType<string>().ToHashSet();

    public static HcState? For(Db db, ReleaseRow r, DateTime nowUtc, List<Inc>? incidents = null)
    {
        var live = LiveApi.StateOf(db, r.Id);
        if (Window(r, live) is not { } w) return null;
        var found = Matches(db, r, w, AppsOf(db, r.Id, ReleaseApi.Entries(db, r.Id)), incidents ?? Incidents(db), DismissedOf(db, r.Id));
        var now = new DateTimeOffset(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc));
        var active = now >= w.From && now <= w.Until;
        return new(active, w.From.ToString("o"), w.Until.ToString("o"), found,
            active && live.Live != LiveApi.RolledBack && found.Count(i => i.Open) >= RollbackAt);
    }

    /// <summary>Zuordnung lösen: der Incident hat nichts mit dem Release zu tun.</summary>
    public static void Dismiss(Db db, long rid, string number, string user) => db.Write(tx =>
    {
        PilotStore.Put(tx, Prefix(rid) + PilotStore.H(number), new Dismissed(number, user, AppClock.UtcNow.ToString("o")));
        tx.Audit(user, "Hypercare: Incident gehört nicht zum Release", $"Release #{rid}, Incident {number}");
        return 0;
    });
}

// ---------- 3: Risiko und Konflikte aus der eigenen Geschichte ----------

public sealed record PilotWarning(string Id, string Level, string Title, string Why, GoFix? Fix);

public static class History
{
    public const int Recent = 3, OtherCustomersDays = 60, KbDays = 180;

    private sealed record Past(long Id, string Name, string Customer, string Planned, string Live, string RollbackReason, string Status);

    private static readonly Regex Kb = new(@"\bKB\d{6,8}\b", RegexOptions.IgnoreCase);

    private static string D(string iso) => DateOnly.TryParseExact(iso, "yyyy-MM-dd", out var d) ? d.ToString("dd.MM.yyyy") : iso;

    public static List<PilotWarning> For(Db db, IConfiguration cfg, ReleaseRow r, List<Entry> entries, ClaimsPrincipal u, DateTime nowUtc)
    {
        var list = new List<PilotWarning>();
        if (entries.Count == 0 && r.Planned.Length == 0) return list;
        var author = u.IsInRole(Roles.Author) && r.Status != Statuses.Approved;
        var before = r.Planned.Length > 0 ? r.Planned : AppClock.DateOf(nowUtc).ToString("yyyy-MM-dd");
        var past = db.Query("SELECT id, name, customer, planned, live_state, rollback_reason, status FROM releases WHERE id<>$a AND planned<>'' AND planned<$b ORDER BY planned DESC",
            x => new Past(x.GetInt64(0), x.GetString(1), x.GetString(2), x.GetString(3), x.GetString(4), x.GetString(5), x.GetString(6)), r.Id, before);
        var incidents = Hypercare.Incidents(db);
        var entriesOf = new Dictionary<long, List<Entry>>();
        List<Entry> E(long id) => entriesOf.TryGetValue(id, out var l) ? l : entriesOf[id] = ReleaseApi.Entries(db, id);
        string Text(Entry e) => e.Title + " " + e.Impact + " " + e.Description + " " + e.TextTech;

        // Was nach einem früheren Release schiefging, für eine Applikation oder ein Update.
        List<string> Trouble(Past p, Func<string, bool> concerns)
        {
            var found = new List<string>();
            if (p.Live == LiveApi.RolledBack) found.Add("zurückgerollt" + (p.RollbackReason.Length > 0 ? $": {PilotStore.Cut(p.RollbackReason, 80)}" : ""));
            var row = new ReleaseRow(p.Id, p.Name, p.Customer, "", p.Status, p.Planned);
            if (Hypercare.Window(row, LiveApi.StateOf(db, p.Id)) is { } w)
            {
                var hc = Hypercare.Matches(db, row, w, Hypercare.AppsOf(db, p.Id, E(p.Id)), incidents, Hypercare.DismissedOf(db, p.Id))
                    .Where(i => concerns(i.Subject + " " + i.App)).ToList();
                if (hc.Count > 0) found.Add((hc.Count == 1 ? "Incident " : "Incidents ") + string.Join(", ", hc.Take(3).Select(i => i.Number)) + " danach");
            }
            var check = db.Query("SELECT content FROM release_checks WHERE release_id=$a ORDER BY id DESC LIMIT 1", x => x.GetString(0), p.Id).FirstOrDefault();
            if (check is not null && PilotStore.Parse<VerifyResult>(check) is { } v && v.Rows.Any(x => x.Result is "deviation" or "missing" && concerns(x.Name)))
                found.Add("Soll/Ist mit Abweichung");
            return found;
        }

        // 1 Gleiche Applikation beim gleichen Kunden: die letzten Updates.
        var apps = Hypercare.AppsOf(db, r.Id, entries);
        foreach (var app in apps)
        {
            bool Concerns(string s) => Verify.Mentions(s, app);
            var mine = entries.Where(e => Concerns(Text(e))).ToList();
            if (mine.Count == 0) continue;
            // Ohne Kunde gibt es kein «gleicher Kunde».
            var same = r.Customer.Trim().Length == 0 ? [] : past.Where(p => p.Customer.Equals(r.Customer, StringComparison.OrdinalIgnoreCase) && E(p.Id).Any(e => Concerns(Text(e)))).Take(Recent).ToList();
            var bad = same.Select(p => (p, t: Trouble(p, Concerns))).Where(x => x.t.Count > 0).ToList();
            if (bad.Count > 0)
            {
                var high = bad.Count >= 2 || bad.Any(x => x.p.Live == LiveApi.RolledBack);
                var why = string.Join(" · ", bad.Select(x => $"{x.p.Name} ({D(x.p.Planned)}): {string.Join(", ", x.t)}"));
                var target = mine.FirstOrDefault(e => !e.SpecialTest);
                list.Add(new($"app:{PilotStore.H(app)}", high ? "hoch" : "mittel",
                    same.Count == 1 ? $"{app}: beim letzten Update gab es Probleme" : $"{app}: bei {bad.Count} der letzten {same.Count} Updates gab es Probleme", why,
                    author && target is not null ? new("«Speziell testen» setzen", null,
                        [new TipCall("POST", $"/api/entries/{target.Id}/special-test", new() { ["hint"] = PilotStore.Cut("Wegen früherer Probleme: " + why, Limits.TestHint - 4) })],
                        $"{T(target)} ist als «speziell testen» markiert.") : null));
                continue;
            }
            // 2 Gleiche Applikation bei einem anderen Kunden, kürzlich.
            var since = DateOnly.TryParseExact(before, "yyyy-MM-dd", out var b) ? b.AddDays(-OtherCustomersDays).ToString("yyyy-MM-dd") : "";
            var other = past.Where(p => !p.Customer.Equals(r.Customer, StringComparison.OrdinalIgnoreCase) && string.CompareOrdinal(p.Planned, since) >= 0
                && E(p.Id).Any(e => Concerns(Text(e)))).Select(p => (p, t: Trouble(p, Concerns))).FirstOrDefault(x => x.t.Count > 0);
            if (other.p is not null)
                list.Add(new($"other:{PilotStore.H(app)}", "mittel", $"{app}: beim Kunden {other.p.Customer} gab es kürzlich Probleme",
                    $"{other.p.Name} ({D(other.p.Planned)}): {string.Join(", ", other.t)}", null));
        }

        // 3 Windows-Updates, die anderswo Probleme machten.
        var kbs = entries.SelectMany(e => Kb.Matches(Text(e)).Select(m => m.Value.ToUpperInvariant())).Distinct().ToList();
        if (kbs.Count > 0)
        {
            var since = DateOnly.TryParseExact(before, "yyyy-MM-dd", out var b) ? b.AddDays(-KbDays).ToString("yyyy-MM-dd") : "";
            foreach (var kb in kbs)
            {
                bool Concerns(string s) => s.Contains(kb, StringComparison.OrdinalIgnoreCase);
                var hit = past.Where(p => string.CompareOrdinal(p.Planned, since) >= 0 && E(p.Id).Any(e => Concerns(Text(e))))
                    .Select(p => (p, t: Trouble(p, s => Concerns(s) || E(p.Id).Any(e => Concerns(Text(e)) && PilotStore.AppsIn(e.Impact).Any(a => Verify.Mentions(s, a)))))).FirstOrDefault(x => x.t.Count > 0);
                if (hit.p is null) continue;
                list.Add(new($"kb:{kb}", hit.p.Live == LiveApi.RolledBack ? "hoch" : "mittel", $"{kb} war in einem Release mit Problemen",
                    $"{hit.p.Name}, Kunde {hit.p.Customer} ({D(hit.p.Planned)}): {string.Join(", ", hit.t)}", null));
            }
        }

        // 4 Konflikte am Einführungstag: anderes Release des Kunden, Termin, kein Wartungstag. Freeze steht in «Bis Go fehlt noch».
        if (r.Status != Statuses.Approved && DateOnly.TryParseExact(r.Planned, "yyyy-MM-dd", out var day) && day >= AppClock.DateOf(nowUtc))
        {
            var maintenance = CalendarApi.MaintenanceDays(db, cfg);
            var others = db.Query("SELECT id, name, customer, planned FROM releases WHERE planned<>'' AND archived_at=''", x => (x.GetInt64(0), x.GetString(1), x.GetString(2), x.GetString(3)));
            var events = db.Query("SELECT date, title FROM calendar_events", x => (x.GetString(0), x.GetString(1)));
            foreach (var c in Conflicts.Check(day, r.Customer, r.Id, [], others, events, maintenance).Where(c => !c.Ok))
            {
                GoFix? fix = null;
                if (author && c.Text.StartsWith("Kein Wartungstag", StringComparison.Ordinal) && Tips.NextFreeDay(day.AddDays(-1), CockpitApi.Freezes(db, r.Customer), maintenance) is { } n && n != day)
                    fix = new($"Auf {n:dd.MM.} verschieben", null, [new TipCall("PUT", $"/api/releases/{r.Id}/planned", new() { ["planned"] = n.ToString("yyyy-MM-dd") })], $"Einführung auf {n:dd.MM.yyyy} verschoben.");
                list.Add(new("tag:" + PilotStore.H(c.Text), "mittel", c.Text, $"Einführung {Tips.DayName(day)}, {day:dd.MM.yyyy}.", fix));
            }
        }
        return list.OrderBy(w => w.Level == "hoch" ? 0 : 1).ToList();
    }

    private static string T(Entry e) => "«" + (e.Title.Length > 0 ? e.Title : "ohne Titel") + "»";
}

// ---------- 6: Wochen-Briefing auf «Mein Tag» ----------

public sealed record BriefItem(string Level, string Title, string Detail, string Href, string Label);

public static class Briefing
{
    public const int AheadDays = 14, BackDays = 7;

    public static List<BriefItem> For(Db db, IConfiguration cfg, ClaimsPrincipal u, DateTime nowUtc)
    {
        var list = new List<BriefItem>();
        var today = AppClock.DateOf(nowUtc);
        var ahead = today.AddDays(AheadDays).ToString("yyyy-MM-dd");
        var back = today.AddDays(-BackDays).ToString("yyyy-MM-dd");
        var iso = today.ToString("yyyy-MM-dd");
        var simple = Workflow.IsSimple(db);
        var releases = db.Query("SELECT id FROM releases WHERE archived_at='' AND planned<>'' AND planned>=$a AND planned<=$b ORDER BY planned, id",
            x => x.GetInt64(0), back, ahead).Select(id => ReleaseApi.Get(db, id)!).ToList();
        var incidents = Hypercare.Incidents(db);
        HeatState? heat = null;
        string In(DateOnly d) => d == today ? "heute" : d == today.AddDays(1) ? "morgen" : d > today ? $"in {d.DayNumber - today.DayNumber} Tagen" : $"vor {today.DayNumber - d.DayNumber} Tagen";

        foreach (var r in releases)
        {
            if (!DateOnly.TryParseExact(r.Planned, "yyyy-MM-dd", out var day)) continue;
            var cockpit = $"#/release/{r.Id}";
            var entries = ReleaseApi.Entries(db, r.Id);
            if (day >= today && r.Status != Statuses.Approved)
            {
                var gates = CockpitApi.GatesFor(db, r, entries, heat ??= HeatState.Load(db));
                var open = GoList.For(db, cfg, r, entries, gates, u, today).Where(i => i.Blocking).ToList();
                if (open.Count > 0)
                    list.Add(new(day.DayNumber - today.DayNumber <= 3 ? "rot" : "orange", $"«{r.Name}» geht {In(day)} live, {open.Count} {(open.Count == 1 ? "Punkt fehlt" : "Punkte fehlen")}",
                        string.Join(" · ", open.Take(2).Select(i => i.Title)), cockpit, "Bis Go ansehen"));
                else list.Add(new("gruen", $"«{r.Name}» ist bereit für das Go", $"Einführung {In(day)}, alle Gates erfüllt.", cockpit, "Cockpit"));
                if (!simple && u.IsInRole(Roles.Author) && PilotInboxes.For(db, r, nowUtc) is { } inbox && inbox.Items.Count(i => i.New) is var n and > 0)
                    list.Add(new("orange", $"{(r.Customer.Length > 0 ? r.Customer + ": " : "")}{n} {(n == 1 ? "neuer Vorschlag" : "neue Vorschläge")} vom Autopiloten",
                        $"Für «{r.Name}». " + string.Join(" · ", inbox.Items.Where(i => i.New).Take(2).Select(i => i.Title)), cockpit, "Ansehen"));
            }
            else if (day >= today) list.Add(new("blau", $"«{r.Name}» geht {In(day)} live", "Go ist erteilt.", $"#/golive/{r.Id}", "Ablauf"));
            else if (r.Status == Statuses.Approved)
            {
                // Nach dem Go-Live: Hypercare und Soll/Ist.
                if (Hypercare.For(db, r, nowUtc, incidents) is { Incidents.Count: > 0 } hc)
                    list.Add(new(hc.SuggestRollback ? "rot" : "orange", $"«{r.Name}»: {hc.Incidents.Count} {(hc.Incidents.Count == 1 ? "Incident" : "Incidents")} nach dem Go-Live",
                        string.Join(" · ", hc.Incidents.Take(2).Select(i => $"{i.Number} {PilotStore.Cut(i.Subject, 50)}")), cockpit, "Ansehen"));
                var check = db.Query("SELECT content FROM release_checks WHERE release_id=$a ORDER BY id DESC LIMIT 1", x => x.GetString(0), r.Id).FirstOrDefault();
                if (check is not null && PilotStore.Parse<VerifyResult>(check) is { } v)
                    list.Add(new(v.Deviations + v.Unplanned > 0 ? "orange" : "gruen", $"«{r.Name}»: Soll/Ist {(v.Deviations + v.Unplanned > 0 ? "mit Abweichungen" : "sauber")}", v.Summary, $"#/sollist/{r.Id}", "Bericht"));
            }
        }

        // Freeze-Fenster, die in den nächsten 7 Tagen beginnen.
        var week = today.AddDays(7).ToString("yyyy-MM-dd");
        foreach (var (start, end, name) in db.Query("SELECT start_date, end_date, name || CASE WHEN customer<>'' THEN ' (' || customer || ')' ELSE '' END FROM freeze_windows WHERE start_date>=$a AND start_date<=$b ORDER BY start_date",
                     x => (x.GetString(0), x.GetString(1), x.GetString(2)), iso, week))
        {
            if (!DateOnly.TryParseExact(start, "yyyy-MM-dd", out var sd) || !DateOnly.TryParseExact(end, "yyyy-MM-dd", out var ed)) continue;
            list.Add(new("blau", $"Freeze «{name}» beginnt {In(sd)}", $"Vom {sd:dd.MM.} bis {ed:dd.MM.yyyy}.", "#/kalender/" + start[..7], "Kalender"));
        }

        var order = new[] { "rot", "orange", "blau", "gruen" };
        return list.OrderBy(i => Array.IndexOf(order, i.Level)).Take(12).ToList();
    }
}
