using System.Security.Claims;
using System.Text.Json;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record HeatEntryIn(long? ReleaseId, string? Category);

/// <summary>
/// Gespeicherte Heat-Changes ansehen (alle angemeldeten Personen) und aus einem Change einen Release-Eintrag anlegen (Autor).
/// Einrichten und Importieren bleibt in <see cref="HeatApi"/> bei den Administratoren.
/// </summary>
public static class HeatChangesApi
{
    private static readonly string[] DescriptionCols = ["description", "beschreibung", "details"];
    private static readonly string[] OwnerCols = ["owner", "verantwortlich", "verantwortliche person", "besitzer"];

    private sealed record Row(string Number, string Status, string Subject, string Source, string FetchedAt, Dictionary<string, string> Extra);
    private sealed record Use(long EntryId, long ReleaseId, string Release, string Title, bool Archived, string Reference);

    private static Dictionary<string, string> Parse(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    private static List<Row> Rows(Db db, string? number = null) =>
        db.Query("SELECT number, status, subject, source, fetched_at, extra FROM heat_changes" + (number is null ? "" : " WHERE number=$a"),
            r => new Row(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), Parse(r.GetString(5))),
            number is null ? Array.Empty<object>() : new object[] { number });

    /// <summary>Welche Einträge welche Change-Nummer im Feld «Heat-Ticket» nennen.</summary>
    private static ILookup<string, Use> Uses(Db db) =>
        db.Query("""
            SELECT e.id, e.release_id, r.name, e.title, r.archived_at, e.reference FROM entries e JOIN releases r ON r.id=e.release_id
            WHERE e.reference<>'' ORDER BY r.planned DESC, e.id
            """, r => new Use(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4).Length > 0, r.GetString(5)))
            .SelectMany(u => HeatSettings.Numbers(u.Reference).Select(n => (n, u)))
            .ToLookup(x => x.n, x => x.u);

    /// <summary>Wert der ersten passenden Spalte: zuerst gleicher Name, dann Name enthält das Wort.</summary>
    public static string Pick(IReadOnlyDictionary<string, string> extra, string[] names)
    {
        foreach (var n in names)
            foreach (var (k, v) in extra) if (string.Equals(k.Trim(), n, StringComparison.OrdinalIgnoreCase) && v.Length > 0) return v;
        foreach (var n in names)
            foreach (var (k, v) in extra) if (k.Contains(n, StringComparison.OrdinalIgnoreCase) && v.Length > 0) return v;
        return "";
    }

    private static string Cut(string s, int max) => s.Length > max ? s[..max] : s;

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/heat/changes", (Db db) =>
        {
            var state = HeatState.Load(db);
            var uses = Uses(db);
            var rows = Rows(db);
            var columns = rows.SelectMany(r => r.Extra.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var releases = db.Query("SELECT id, name, customer, planned FROM releases WHERE archived_at='' ORDER BY planned DESC, id DESC",
                r => new { id = r.GetInt64(0), name = r.GetString(1), customer = r.GetString(2), planned = r.GetString(3) });
            return new
            {
                active = state.Active, dataAt = state.DataAt?.ToString("o"), source = state.Source, approvedStatuses = state.Approved,
                columns, releases,
                changes = rows.OrderByDescending(r => long.TryParse(r.Number, out var n) ? n : 0).Select(r => new
                {
                    r.Number, r.Status, r.Subject, r.Source, r.FetchedAt, approved = state.IsApproved(r.Number), extra = r.Extra,
                    uses = uses[r.Number].Select(u => new { u.EntryId, u.ReleaseId, release = u.Release, u.Title, u.Archived }),
                }),
            };
        });

        app.MapPost("/api/heat/changes/{number}/entry", (string number, HeatEntryIn input, ClaimsPrincipal u, Db db) =>
        {
            if (input.ReleaseId is not { } rid) return Http.Fail(400, "Bitte ein Release wählen.");
            if (input.Category is not null && !Limits.Categories.Contains(input.Category)) return Http.Fail(400, "Unbekannte Kategorie");
            var c = Rows(db, number).FirstOrDefault();
            if (c is null) return Http.Fail(404, $"Change {number} ist nicht gespeichert. Zuerst den Heat-Export importieren.");
            var entry = new EntryIn(input.Category, Cut(c.Subject.Length > 0 ? c.Subject : $"Change {c.Number}", Limits.Title),
                Cut(Pick(c.Extra, DescriptionCols), Limits.Text), "", c.Number, Owner: Cut(Pick(c.Extra, OwnerCols), Limits.Reference));
            var user = u.Login();
            return db.Write(tx =>
            {
                var rel = tx.Read("SELECT name, archived_at FROM releases WHERE id=$a", r => (Name: r.GetString(0), Archived: r.GetString(1).Length > 0), rid);
                if (rel.Count == 0) return Http.Fail(404, "Das Release gibt es nicht.");
                if (rel[0].Archived) return Http.Fail(400, "Das Release ist archiviert.");
                var dup = tx.Read("SELECT id, title, reference FROM entries WHERE release_id=$a AND reference<>''", r => (Id: r.GetInt64(0), Title: r.GetString(1), Ref: r.GetString(2)), rid)
                    .FirstOrDefault(e => HeatSettings.Numbers(e.Ref).Contains(c.Number));
                if (dup.Id != 0) return Http.Fail(409, $"Change {c.Number} steht in diesem Release schon im Eintrag «{dup.Title}».");
                var eid = EntryApi.Create(tx, rid, entry, user, $"Release #{rid}, aus Heat-Change {c.Number}");
                return Results.Ok(new { id = eid, releaseId = rid });
            });
        }).RequireAuthorization(Roles.Author);
    }
}
