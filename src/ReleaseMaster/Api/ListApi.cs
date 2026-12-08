using System.Security.Claims;
using System.Text.Json;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record CommitAllIn(List<ImportRequest>? Apps, List<ListImportRequest>? Lists);

/// <summary>Eigene Listen aus importierten Dateien und das Speichern aller Blätter einer Datei in einem Schritt.</summary>
public static class ListApi
{
    private static string Cut(string s) => s.Length > 200 ? s[..200] : s;

    private static ListImportRequest Clean(ListImportRequest r) => r with
    {
        File = Cut(Path.GetFileName(r.File ?? "")), Table = Cut(r.Table ?? ""), Name = r.Name ?? "", Kind = r.Kind ?? "",
        Header = r.Header ?? [], Rows = r.Rows ?? [], Lines = r.Lines ?? [], Key = r.Key ?? "", FileHash = Limits.Sha256(r.FileHash),
    };

    private sealed record Head(long Id, string Name, string Kind, string Columns, string Key, string Origin, string UpdatedAt, string UpdatedBy, long Count);

    private static List<Head> Heads(Db db, long? id = null) => db.Query(
        "SELECT l.id, l.name, l.kind, l.columns, l.key_column, l.origin, l.updated_at, l.updated_by, " +
        "(SELECT COUNT(*) FROM list_rows r WHERE r.list_id=l.id) FROM lists l WHERE $a IS NULL OR l.id=$a ORDER BY l.name COLLATE NOCASE",
        r => new Head(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7), r.GetInt64(8)),
        (object?)id ?? DBNull.Value);

    private static string[] Columns(string json)
    {
        try { return JsonSerializer.Deserialize<string[]>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/lists", (Db db) => Heads(db).Select(h => new
        {
            h.Id, h.Name, h.Kind, columns = Columns(h.Columns), key = h.Key, h.Origin, h.UpdatedAt, h.UpdatedBy, rows = h.Count,
        }));

        app.MapGet("/api/lists/{id:long}", (long id, Db db) =>
        {
            if (Heads(db, id).FirstOrDefault() is not { } h) return Results.NotFound();
            var rows = db.Query("SELECT id, cells, origin FROM list_rows WHERE list_id=$a ORDER BY position",
                r => new { id = r.GetInt64(0), cells = Lists.Cells(r.GetString(1)), origin = r.GetString(2) }, id);
            return Results.Ok(new { h.Id, h.Name, h.Kind, columns = Columns(h.Columns), key = h.Key, h.Origin, h.UpdatedAt, h.UpdatedBy, rows });
        });

        app.MapDelete("/api/lists/{id:long}", (long id, ClaimsPrincipal u, Db db) => db.Write(tx =>
        {
            if (tx.Scalar("SELECT name FROM lists WHERE id=$a", id) is not string name) return Results.NotFound();
            tx.Exec("DELETE FROM list_rows WHERE list_id=$a", id);
            tx.Exec("DELETE FROM lists WHERE id=$a", id);
            tx.Audit(u.Login(), "Liste gelöscht", $"#{id} {name}");
            return Results.Ok();
        })).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/lists/import/preview", (ListImportRequest r, Db db) =>
        {
            try { return Results.Ok(Lists.Preview(db, Clean(r))); }
            catch (ImportException e) { return Results.BadRequest(e.Message); }
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(AdminApi.ImportMaxBytes)).RequireAuthorization(Roles.Author);

        // Speichert alle gewählten Blätter einer Datei in einer einzigen Änderung: geht eines schief, bleibt alles wie vorher.
        app.MapPost("/api/import/commit-all", (CommitAllIn input, ClaimsPrincipal u, Db db) =>
        {
            var apps = input.Apps ?? [];
            var lists = (input.Lists ?? []).Select(Clean).ToList();
            if (apps.Count + lists.Count == 0) return Results.BadRequest("Es ist kein Blatt zum Speichern gewählt.");
            var names = lists.Select(l => TableReader.OneLine(l.Name)).ToList();
            if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Count)
                return Results.BadRequest("Zwei Blätter sollen in dieselbe Liste. Bitte verschiedene Namen geben.");
            try
            {
                return Results.Ok(db.Write(tx => new
                {
                    apps = apps.Select(a => new { table = a.Table, result = AppImport.Commit(tx, AppApi.Clean(a), u.Login()) }).ToList(),
                    lists = lists.Select(l => new { table = l.Table, result = Lists.Commit(tx, l, u.Login()) }).ToList(),
                }));
            }
            catch (ImportException e) { return Results.BadRequest(e.Message); }
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(AdminApi.ImportMaxBytes)).RequireAuthorization(Roles.Author);
    }
}
