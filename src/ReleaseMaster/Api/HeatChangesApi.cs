using System.Security.Claims;
using System.Text.Json;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record HeatEntryIn(long? ReleaseId, string? Category, string? CabException = null, bool? SpecialTest = null, string? TestHint = null);
public sealed record HeatEntriesIn(long? ReleaseId, string? Category, string[]? Numbers, string? CabException = null, bool? SpecialTest = null, string? TestHint = null);
public sealed record HeatShortIn(string? Title);

/// <summary>
/// Gespeicherte Heat-Changes, -Incidents und -Problems ansehen (alle angemeldeten Personen) und einzeln oder mehrere als Einträge
/// an ein Release hängen (Autor). Einrichten und Importieren bleibt in <see cref="HeatApi"/> bei den Administratoren.
/// </summary>
public static class HeatChangesApi
{
    public const int MaxAttach = 200;
    private static readonly string[] DescriptionCols = ["description", "beschreibung", "details", "symptom"];
    private static readonly string[] OwnerCols = ["owner", "verantwortlich", "verantwortliche person", "besitzer"];

    /// <summary>Changes, Incidents oder Problems: Tabelle, Bezeichnung, wie die Nummer im Feld «Heat-Ticket» steht und wie man sie dort findet.</summary>
    private sealed record Kind(string Path, string Label, string RefPrefix, Func<string, string[]> NumbersOf, string DefaultCategory);
    private static readonly Kind ChangeKind = new("changes", "Change", "", HeatSettings.Numbers, Limits.Categories[0]);
    private static readonly Kind IncidentKind = new("incidents", "Incident", "INC ", HeatSettings.IncidentNumbers, "Fehlerbehebung");
    private static readonly Kind ProblemKind = new("problems", "Problem", "PRB ", HeatSettings.ProblemNumbers, "Fehlerbehebung");

    /// <summary>Inhalt des Feldes «Ticket» für eine Nummer: Incidents «INC n», Problems «PRB n», Changes die Nummer allein,
    /// kurze Change-Nummern (z. B. aus Jira) als «CHG n», damit sie als Change erkannt werden.</summary>
    private static string Ref(Kind k, string number) => k.RefPrefix.Length == 0 && number.Length < 3 ? "CHG " + number : k.RefPrefix + number;

    private sealed record Row(string Number, string Status, string Subject, string Source, string FetchedAt, Dictionary<string, string> Extra,
        string ShortTitle = "", string ShortBy = "", string ShortAt = "", string Tool = "")
    {
        /// <summary>Angezeigter Name: bestätigter Kurzname, sonst Vorschlag der Regel.</summary>
        public string Display => ShortTitle.Length > 0 ? ShortTitle : HeatNames.Suggest(Subject);
    }
    private sealed record Use(long EntryId, long ReleaseId, string Release, string Title, bool Archived, string Reference, bool NoCab = false, bool SpecialTest = false);

    private static Dictionary<string, string> Parse(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    /// <summary>Gespeichertes Ticket für die Kundensicht (Anzeigename, Betreff aus Heat, alle Spalten des Exports).</summary>
    internal sealed record Ticket(string Kind, string Number, string Status, string Title, string Original, string FetchedAt, Dictionary<string, string> Extra);

    /// <summary>Alle gespeicherten Tickets einer Art: changes, incidents oder problems.</summary>
    internal static List<Ticket> Tickets(Db db, string kind)
    {
        var k = kind switch { "incidents" => IncidentKind, "problems" => ProblemKind, _ => ChangeKind };
        return Rows(db, k).Select(r => new Ticket(k.Path, r.Number, r.Status, r.Display, r.Subject, r.FetchedAt, r.Extra)).ToList();
    }

    /// <summary>Welche Tickets zum Kunden des Release passen. Fremde Tickets fallen weg; solche ohne erkennbaren Kunden nur mit <paramref name="withUnknown"/>.</summary>
    private static (List<Row> Rows, int Other, int Unknown) ForCustomer(Db db, ReleaseRow rel, List<Row> rows, bool withUnknown)
    {
        if (rel.Customer.Trim().Length == 0) return (rows, 0, 0);
        var cards = Customers.All(db);
        var card = Customers.Find(db, rel.Customer);
        var apps = Apps.All(db);
        var keep = new List<Row>(); int other = 0, unknown = 0;
        foreach (var r in rows)
        {
            var fit = CustomerView.Fit(rel.Customer, card, CustomerView.CustomerOf(cards, apps, r.Extra, r.Subject));
            if (fit == CustomerFit.Match || fit == CustomerFit.Unknown && withUnknown) keep.Add(r);
            else if (fit == CustomerFit.Other) other++; else unknown++;
        }
        return (keep, other, unknown);
    }

    private static string RowSql(Kind k) =>
        k == ChangeKind ? "SELECT number, status, subject, source, fetched_at, extra, short_title, short_by, short_at, tool FROM heat_changes"
            : $"SELECT number, status, subject, 'Export', fetched_at, extra, short_title, short_by, short_at, tool FROM {HeatNames.Table(k.Path)}";

    private static Row ReadRow(System.Data.Common.DbDataReader r) =>
        new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), Parse(r.GetString(5)),
            r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9));

    private static List<Row> Rows(Db db, Kind k) => db.Query(RowSql(k), ReadRow);

    /// <summary>Nur die genannten Tickets: wenige Zeilen über den Schlüssel statt der ganzen Tabelle samt Spalten des Exports.</summary>
    private static List<Row> Rows(Db db, Kind k, IEnumerable<string> numbers)
    {
        var list = new List<Row>();
        // Parameter heissen $a bis $z: in Paketen abfragen.
        foreach (var part in numbers.Distinct().Chunk(20))
            list.AddRange(db.Query($"{RowSql(k)} WHERE number IN ({string.Join(",", part.Select((_, i) => "$" + (char)('a' + i)))})", ReadRow, [.. part]));
        return list;
    }

    /// <summary>Welche Einträge welche Nummer im Feld «Heat-Ticket» nennen.</summary>
    private static ILookup<string, Use> Uses(Db db, Kind k) =>
        db.Query("""
            SELECT e.id, e.release_id, r.name, e.title, r.archived_at, e.reference, e.cab_exception, e.special_test FROM entries e JOIN releases r ON r.id=e.release_id
            WHERE e.reference<>'' ORDER BY r.planned DESC, e.id
            """, r => new Use(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4).Length > 0, r.GetString(5), r.GetString(6).Trim().Length > 0,
                r.GetInt64(7) != 0))
            .SelectMany(u => k.NumbersOf(u.Reference).Select(n => (n, u)))
            .ToLookup(x => x.n, x => x.u);

    /// <summary>Wert der ersten passenden Spalte: zuerst gleicher Name, dann Name enthält das Wort.</summary>
    public static string Pick(IReadOnlyDictionary<string, string> extra, string[] names)
    {
        foreach (var n in names)
            foreach (var (key, v) in extra) if (string.Equals(key.Trim(), n, StringComparison.OrdinalIgnoreCase) && v.Length > 0) return v;
        foreach (var n in names)
            foreach (var (key, v) in extra) if (key.Contains(n, StringComparison.OrdinalIgnoreCase) && v.Length > 0) return v;
        return "";
    }

    private static string Cut(string s, int max) => s.Length > max ? s[..max] : s;

    private sealed record AttachResult(IResult? Error, List<long> Created, List<(string Number, string Reason)> Skipped);

    private static AttachResult Failed(int code, string msg) => new(Http.Fail(code, msg), [], []);

    /// <summary>Legt pro Ticket einen Eintrag im Release an, alles in einer Änderung. Unbekannte oder schon verwendete werden übersprungen.</summary>
    private static AttachResult Attach(Db db, Kind k, long? releaseId, string? category, string[] numbers, string user, string? cabException = null,
        bool? specialTest = null, string? testHint = null)
    {
        if (releaseId is not { } rid) return Failed(400, "Bitte ein Release wählen.");
        if (testHint?.Length > Limits.TestHint) return Failed(400, $"Testhinweis ist länger als {Limits.TestHint} Zeichen");
        if (cabException?.Length > Limits.CabReason) return Failed(400, $"Begründung für die Ausnahme ohne CAB ist länger als {Limits.CabReason} Zeichen");
        if (category is not null && !Limits.Categories.Contains(category)) return Failed(400, "Unbekannte Kategorie");
        var rows = Rows(db, k, numbers).ToDictionary(c => c.Number);
        if (numbers.Length == 1 && rows.Count == 0) return Failed(404, $"{k.Label} {numbers[0]} ist nicht gespeichert. Zuerst den Export aus dem Ticket-System importieren.");
            var relRow = ReleaseApi.Get(db, rid);
            var relCard = relRow is null ? null : Customers.Find(db, relRow.Customer);
            var cards = Customers.All(db); var apps = Apps.All(db);
        return db.Write(tx =>
        {
            var rel = tx.Read("SELECT archived_at, delete_requested_by FROM releases WHERE id=$a", r => (Archived: r.GetString(0).Length > 0, Pending: r.GetString(1).Length > 0), rid);
            if (rel.Count == 0) return Failed(404, "Das Release gibt es nicht.");
            if (rel[0].Archived) return Failed(400, "Das Release ist archiviert.");
            // Wie ArchiveGuard: Mit offenem Löschantrag bleibt der Stand eingefroren (die Release-ID steht hier im Body, nicht in der URL).
            if (rel[0].Pending) return Failed(409, ArchiveGuard.DeletePending);
            var existing = tx.Read("SELECT title, reference FROM entries WHERE release_id=$a AND reference<>''", r => (Title: r.GetString(0), Ref: r.GetString(1)), rid)
                .SelectMany(e => k.NumbersOf(e.Ref).Select(n => (n, e.Title))).GroupBy(x => x.n).ToDictionary(g => g.Key, g => g.First().Title);
            var created = new List<long>();
            var skipped = new List<(string Number, string Reason)>();
            foreach (var n in numbers)
            {
                if (!rows.TryGetValue(n, out var c)) { skipped.Add((n, $"{k.Label} {n} ist nicht gespeichert.")); continue; }
                if (existing.TryGetValue(n, out var title)) { skipped.Add((n, $"{k.Label} {n} steht in diesem Release schon im Eintrag «{title}».")); continue; }
                // Ein Release zeigt nur Tickets seines Kunden: ein Ticket eines anderen Kunden lässt sich nicht anhängen.
                if (relRow is not null && CustomerView.Fit(relRow.Customer, relCard, CustomerView.CustomerOf(cards, apps, c.Extra, c.Subject)) == CustomerFit.Other)
                { skipped.Add((n, $"{k.Label} {n} gehört zu einem anderen Kunden als das Release ({relRow.Customer}).")); continue; }
                // Titel ist der Kurzname (bestätigt oder Vorschlag der Regel); der Betreff aus Heat bleibt beim Ticket gespeichert.
                var entry = new EntryIn(category ?? k.DefaultCategory, Cut(c.Display.Length > 0 ? c.Display : $"{k.Label} {c.Number}", Limits.Title),
                    Cut(Pick(c.Extra, DescriptionCols), Limits.Text), "", Ref(k, c.Number), Owner: Cut(Pick(c.Extra, OwnerCols), Limits.Reference))
                    { CabException = string.IsNullOrWhiteSpace(cabException) ? null : cabException,
                      SpecialTest = specialTest == true ? true : null, TestHint = specialTest == true ? testHint : null };
                created.Add(EntryApi.Create(tx, rid, entry, user, $"Release #{rid}, aus {k.Label} {c.Number}")!.Value);
                existing[n] = entry.Title!;
            }
            return new AttachResult(null, created, skipped);
        });
    }

    public static void Map(WebApplication app)
    {
        foreach (var k in new[] { ChangeKind, IncidentKind, ProblemKind }) MapKind(app, k);
    }

    /// <summary>Hängt gespeicherte Tickets an ein Release, wie «+ Aus Heat» in der Oberfläche (für die Demo-Daten).
    /// <paramref name="kind"/>: changes, incidents oder problems. Gibt die neuen Einträge zurück.</summary>
    internal static List<long> AttachTickets(Db db, string kind, long releaseId, string[] numbers, string user, bool? specialTest = null, string? testHint = null)
    {
        var k = kind switch { "incidents" => IncidentKind, "problems" => ProblemKind, _ => ChangeKind };
        var r = Attach(db, k, releaseId, null, numbers, user, null, specialTest, testHint);
        if (r.Error is not null) throw new InvalidOperationException($"{k.Label} {string.Join(", ", numbers)} liess sich nicht anhängen.");
        return r.Created;
    }

    private static void MapKind(WebApplication app, Kind k)
    {
        // Mit release=ID nur die Tickets dieses Releases und ohne die Spalten des Exports: so lädt das Cockpit
        // wenige Zeilen statt der ganzen Tabelle.
        app.MapGet($"/api/heat/{k.Path}", (long? release, long? forRelease, bool? unassigned, Db db) =>
        {
            var state = HeatState.Load(db);
            var uses = Uses(db, k);
            // Fürs Cockpit (release=ID) nur die Tickets, die ein Eintrag dieses Releases nennt.
            var narrow = release is { } one && forRelease is null;
            var rows = narrow ? Rows(db, k, uses.Where(g => g.Any(x => x.ReleaseId == release)).Select(g => g.Key)) : Rows(db, k);
            var total = narrow ? (int)db.Query($"SELECT COUNT(*) FROM {HeatNames.Table(k.Path)}", r => r.GetInt64(0)).Single() : rows.Count;
            // Mit forRelease=ID nur Tickets des Kunden dieses Releases; Tickets ohne erkennbaren Kunden nur mit unassigned=true.
            int hiddenOther = 0, hiddenUnknown = 0;
            if (forRelease is { } fr && ReleaseApi.Get(db, fr) is { } frel)
                (rows, hiddenOther, hiddenUnknown) = ForCustomer(db, frel, rows, unassigned == true);
            if (release is { } only)
                rows = rows.Where(r => uses[r.Number].Any(x => x.ReleaseId == only)).Select(r => r with { Extra = new Dictionary<string, string>() }).ToList();
            var columns = rows.SelectMany(r => r.Extra.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var releases = db.Query("SELECT id, name, customer, planned FROM releases WHERE archived_at='' ORDER BY planned DESC, id DESC",
                r => new { id = r.GetInt64(0), name = r.GetString(1), customer = r.GetString(2), planned = r.GetString(3) });
            var isChange = k == ChangeKind;
            return new
            {
                kind = k.Path, active = state.Active, total,
                dataAt = isChange ? state.DataAt?.ToString("o") : rows.Select(r => r.FetchedAt).Max(),
                source = isChange ? state.Source : "Export", approvedStatuses = isChange ? state.Approved : Array.Empty<string>(),
                columns, releases, hiddenOther, hiddenUnknown,
                // subject ist der angezeigte Name (Kurzname oder Vorschlag der Regel), original der Betreff aus dem Ticket-System.
                changes = rows.OrderByDescending(r => long.TryParse(r.Number, out var n) ? n : 0).Select(r => new
                {
                    r.Number, r.Status, subject = r.Display, original = r.Subject, r.ShortTitle, r.ShortBy, r.ShortAt,
                    r.Source, r.FetchedAt, approved = isChange && state.IsApproved(r.Number), extra = r.Extra,
                    // Aus welchem Ticket-System; ältere Daten ohne Angabe stammen aus Ivanti (Heat).
                    tool = r.Tool.Length > 0 ? r.Tool : ItsmTools.Ivanti, toolName = ItsmTools.ShortName(ItsmTools.Get(r.Tool.Length > 0 ? r.Tool : ItsmTools.Ivanti)),
                    uses = uses[r.Number].Select(x => new { x.EntryId, x.ReleaseId, release = x.Release, x.Title, x.Archived, noCab = x.NoCab, specialTest = x.SpecialTest }),
                }),
            };
        });

        app.MapPost($"/api/heat/{k.Path}/{{number}}/entry", (string number, HeatEntryIn input, ClaimsPrincipal u, Db db) =>
        {
            var r = Attach(db, k, input.ReleaseId, input.Category, [number], u.Login(), input.CabException, input.SpecialTest, input.TestHint);
            if (r.Error is { } err) return err;
            if (r.Skipped.Count > 0) return Http.Fail(409, r.Skipped[0].Reason);
            return Results.Ok(new { id = r.Created[0], releaseId = input.ReleaseId });
        }).RequireAuthorization(Roles.Author);

        // Mehrere auf einmal anhängen. Was schon im Release steht, wird übersprungen und genannt.
        app.MapPost($"/api/heat/{k.Path}/entries", (HeatEntriesIn input, ClaimsPrincipal u, Db db) =>
        {
            var numbers = (input.Numbers ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct().ToArray();
            if (numbers.Length == 0) return Http.Fail(400, "Bitte mindestens einen Eintrag wählen.");
            if (numbers.Length > MaxAttach) return Http.Fail(400, $"Höchstens {MaxAttach} auf einmal.");
            var r = Attach(db, k, input.ReleaseId, input.Category, numbers, u.Login(), input.CabException, input.SpecialTest, input.TestHint);
            if (r.Error is { } err) return err;
            return Results.Ok(new { created = r.Created, skipped = r.Skipped.Select(x => new { number = x.Number, reason = x.Reason }), releaseId = input.ReleaseId });
        }).RequireAuthorization(Roles.Author);

        // Kurzname bestätigen oder ändern (leer: zurück zum Vorschlag der Regel). Einträge in offenen, nicht freigegebenen Releases,
        // die noch den alten Namen oder den Heat-Betreff tragen, bekommen den neuen Titel mit, wie beim Speichern im Formular.
        app.MapPut($"/api/heat/{k.Path}/{{number}}/short", (string number, HeatShortIn input, ClaimsPrincipal u, Db db, Notifier notifier, IConfiguration cfg, HttpContext ctx) =>
        {
            var title = System.Text.RegularExpressions.Regex.Replace(input.Title ?? "", @"\s+", " ").Trim();
            if (title.Length > HeatNames.MaxLength) return Http.Fail(400, $"Der Kurzname ist länger als {HeatNames.MaxLength} Zeichen.");
            var user = u.Login();
            var reopened = new List<long>();
            var result = db.Write(tx =>
            {
                var row = Rows(db, k, [number]).FirstOrDefault();
                if (row is null) return Http.Fail(404, $"{k.Label} {number} ist nicht gespeichert.");
                var before = row.Display;
                tx.Exec($"UPDATE {HeatNames.Table(k.Path)} SET short_title=$a, short_by=$b, short_at=$c WHERE number=$d",
                    title, title.Length > 0 ? user : "", title.Length > 0 ? AppClock.UtcNow.ToString("o") : "", number);
                var after = title.Length > 0 ? title : HeatNames.Suggest(row.Subject);
                tx.Audit(user, title.Length > 0 ? "Kurzname gesetzt" : "Kurzname zurückgesetzt", $"{k.Label} {number}: «{after}», Betreff im Ticket-System «{row.Subject}»");
                var old = new HashSet<string>([before, row.Subject.Trim(), Cut(row.Subject.Trim(), Limits.Title), HeatNames.Suggest(row.Subject)]);
                var updated = 0; var skipped = 0;
                var ids = Uses(db, k)[number].Where(x => !x.Archived).Select(x => x.EntryId).Distinct().ToArray();
                foreach (var id in ids)
                {
                    var e = tx.Read($"SELECT {Entry.Columns} FROM entries WHERE id=$a", Entry.Read, id).FirstOrDefault();
                    if (e is null || !old.Contains(e.Title.Trim()) || e.Title == Cut(after, Limits.Title)) continue;
                    // Ein freigegebenes Release bleibt zu: dort ändert der Titel erst mit einer bewussten Änderung am Eintrag.
                    if (tx.Scalar("SELECT status FROM releases WHERE id=$a", e.ReleaseId) as string == Statuses.Approved) { skipped++; continue; }
                    // Mit offenem Löschantrag bleibt das Release eingefroren (ArchiveGuard).
                    if ((tx.Scalar("SELECT delete_requested_by FROM releases WHERE id=$a", e.ReleaseId) as string ?? "").Length > 0) { skipped++; continue; }
                    if (EntryApi.Retitle(tx, e, Cut(after, Limits.Title), user, $"Kurzname aus {k.Label} {number}"))
                    {
                        updated++;
                        if (e.Status == Statuses.Approved) reopened.Add(e.Id);
                    }
                    else skipped++;
                }
                return Results.Ok(new { subject = after, shortTitle = title, updated, skipped });
            });
            EntryApi.ReviewAgain(notifier, db, cfg, ctx, u, reopened);
            return result;
        }).RequireAuthorization(Roles.Author);
    }
}
