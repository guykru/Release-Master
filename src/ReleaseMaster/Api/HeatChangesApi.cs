using System.Security.Claims;
using System.Text.Json;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record HeatEntryIn(long? ReleaseId, string? Category, string? CabException = null);
public sealed record HeatEntriesIn(long? ReleaseId, string? Category, string[]? Numbers, string? CabException = null);

/// <summary>
/// Gespeicherte Heat-Changes und -Incidents ansehen (alle angemeldeten Personen) und einzeln oder mehrere als Einträge
/// an ein Release hängen (Autor). Einrichten und Importieren bleibt in <see cref="HeatApi"/> bei den Administratoren.
/// </summary>
public static class HeatChangesApi
{
    public const int MaxAttach = 200;
    private static readonly string[] DescriptionCols = ["description", "beschreibung", "details", "symptom"];
    private static readonly string[] OwnerCols = ["owner", "verantwortlich", "verantwortliche person", "besitzer"];

    /// <summary>Changes oder Incidents: Tabelle, Bezeichnung, wie die Nummer im Feld «Heat-Ticket» steht und wie man sie dort findet.</summary>
    private sealed record Kind(string Path, string Label, string RefPrefix, Func<string, string[]> NumbersOf, string DefaultCategory);
    private static readonly Kind ChangeKind = new("changes", "Change", "", HeatSettings.Numbers, Limits.Categories[0]);
    private static readonly Kind IncidentKind = new("incidents", "Incident", "INC ", HeatSettings.IncidentNumbers, "Fehlerbehebung");

    private sealed record Row(string Number, string Status, string Subject, string Source, string FetchedAt, Dictionary<string, string> Extra);
    private sealed record Use(long EntryId, long ReleaseId, string Release, string Title, bool Archived, string Reference, bool NoCab = false);

    private static Dictionary<string, string> Parse(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    private static List<Row> Rows(Db db, Kind k) =>
        db.Query(k == ChangeKind ? "SELECT number, status, subject, source, fetched_at, extra FROM heat_changes"
                : "SELECT number, status, subject, 'Export', fetched_at, extra FROM heat_incidents",
            r => new Row(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), Parse(r.GetString(5))));

    /// <summary>Welche Einträge welche Nummer im Feld «Heat-Ticket» nennen.</summary>
    private static ILookup<string, Use> Uses(Db db, Kind k) =>
        db.Query("""
            SELECT e.id, e.release_id, r.name, e.title, r.archived_at, e.reference, e.cab_exception FROM entries e JOIN releases r ON r.id=e.release_id
            WHERE e.reference<>'' ORDER BY r.planned DESC, e.id
            """, r => new Use(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4).Length > 0, r.GetString(5), r.GetString(6).Trim().Length > 0))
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
    private static AttachResult Attach(Db db, Kind k, long? releaseId, string? category, string[] numbers, string user, string? cabException = null)
    {
        if (releaseId is not { } rid) return Failed(400, "Bitte ein Release wählen.");
        if (cabException?.Length > Limits.CabReason) return Failed(400, $"Begründung für die Ausnahme ohne CAB ist länger als {Limits.CabReason} Zeichen");
        if (category is not null && !Limits.Categories.Contains(category)) return Failed(400, "Unbekannte Kategorie");
        var rows = Rows(db, k).Where(c => numbers.Contains(c.Number)).ToDictionary(c => c.Number);
        if (numbers.Length == 1 && rows.Count == 0) return Failed(404, $"{k.Label} {numbers[0]} ist nicht gespeichert. Zuerst den Heat-Export importieren.");
        return db.Write(tx =>
        {
            var rel = tx.Read("SELECT archived_at FROM releases WHERE id=$a", r => r.GetString(0).Length > 0, rid);
            if (rel.Count == 0) return Failed(404, "Das Release gibt es nicht.");
            if (rel[0]) return Failed(400, "Das Release ist archiviert.");
            var existing = tx.Read("SELECT title, reference FROM entries WHERE release_id=$a AND reference<>''", r => (Title: r.GetString(0), Ref: r.GetString(1)), rid)
                .SelectMany(e => k.NumbersOf(e.Ref).Select(n => (n, e.Title))).GroupBy(x => x.n).ToDictionary(g => g.Key, g => g.First().Title);
            var created = new List<long>();
            var skipped = new List<(string Number, string Reason)>();
            foreach (var n in numbers)
            {
                if (!rows.TryGetValue(n, out var c)) { skipped.Add((n, $"{k.Label} {n} ist nicht gespeichert.")); continue; }
                if (existing.TryGetValue(n, out var title)) { skipped.Add((n, $"{k.Label} {n} steht in diesem Release schon im Eintrag «{title}».")); continue; }
                var entry = new EntryIn(category ?? k.DefaultCategory, Cut(c.Subject.Length > 0 ? c.Subject : $"{k.Label} {c.Number}", Limits.Title),
                    Cut(Pick(c.Extra, DescriptionCols), Limits.Text), "", k.RefPrefix + c.Number, Owner: Cut(Pick(c.Extra, OwnerCols), Limits.Reference))
                    { CabException = string.IsNullOrWhiteSpace(cabException) ? null : cabException };
                created.Add(EntryApi.Create(tx, rid, entry, user, $"Release #{rid}, aus Heat-{k.Label} {c.Number}")!.Value);
                existing[n] = entry.Title!;
            }
            return new AttachResult(null, created, skipped);
        });
    }

    public static void Map(WebApplication app)
    {
        foreach (var k in new[] { ChangeKind, IncidentKind }) MapKind(app, k);
    }

    private static void MapKind(WebApplication app, Kind k)
    {
        // Mit release=ID nur die Tickets dieses Releases und ohne die Spalten des Exports: so lädt das Cockpit
        // wenige Zeilen statt der ganzen Tabelle.
        app.MapGet($"/api/heat/{k.Path}", (long? release, Db db) =>
        {
            var state = HeatState.Load(db);
            var uses = Uses(db, k);
            var rows = Rows(db, k);
            var total = rows.Count;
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
                columns, releases,
                changes = rows.OrderByDescending(r => long.TryParse(r.Number, out var n) ? n : 0).Select(r => new
                {
                    r.Number, r.Status, r.Subject, r.Source, r.FetchedAt, approved = isChange && state.IsApproved(r.Number), extra = r.Extra,
                    uses = uses[r.Number].Select(x => new { x.EntryId, x.ReleaseId, release = x.Release, x.Title, x.Archived, noCab = x.NoCab }),
                }),
            };
        });

        app.MapPost($"/api/heat/{k.Path}/{{number}}/entry", (string number, HeatEntryIn input, ClaimsPrincipal u, Db db) =>
        {
            var r = Attach(db, k, input.ReleaseId, input.Category, [number], u.Login(), input.CabException);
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
            var r = Attach(db, k, input.ReleaseId, input.Category, numbers, u.Login(), input.CabException);
            if (r.Error is { } err) return err;
            return Results.Ok(new { created = r.Created, skipped = r.Skipped.Select(x => new { number = x.Number, reason = x.Reason }), releaseId = input.ReleaseId });
        }).RequireAuthorization(Roles.Author);
    }
}
