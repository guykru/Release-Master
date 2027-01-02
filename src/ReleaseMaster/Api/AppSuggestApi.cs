using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record AppSuggestApplyIn(long[]? AppIds);
public sealed record AppSuggestColumnsIn(string? Columns);

/// <summary>Applikationen aus den angehängten Heat-Tickets vorschlagen. Verknüpft wird nur auf Bestätigung durch eine Person.</summary>
public static class AppSuggestApi
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/releases/{id:long}/app-suggestions", (long id, Db db) =>
        {
            if (ReleaseApi.Get(db, id) is null) return Results.NotFound();
            var p = AppSuggest.Plan(db, id);
            return Results.Ok(new { columns = p.Columns, auto = p.Auto, configured = AppSuggest.Columns(db), tickets = p.TicketCount, hits = p.Hits, unclear = p.Unclear, notes = p.Notes });
        });

        // Nur die Vorschläge, die die Person angehakt hat, und nur solche, die der Plan jetzt noch vorschlägt.
        app.MapPost("/api/releases/{id:long}/app-suggestions/apply", (long id, AppSuggestApplyIn input, ClaimsPrincipal u, Db db) =>
        {
            if (ReleaseApi.Get(db, id) is null) return Results.NotFound();
            var wanted = (input.AppIds ?? []).Distinct().ToHashSet();
            if (wanted.Count == 0) return Results.BadRequest("Keine Applikation gewählt");
            var plan = AppSuggest.Plan(db, id);
            var take = plan.Hits.Where(h => wanted.Contains(h.AppId)).ToList();
            if (take.Count != wanted.Count) return Results.Conflict("Die Vorschläge haben sich geändert. Bitte neu laden.");
            return db.Write(tx =>
            {
                var release = tx.Scalar("SELECT name FROM releases WHERE id=$a", id) as string ?? "";
                foreach (var h in take) tx.InsertIgnore("release_apps", ["release_id", "app_id"], ["release_id", "app_id"], id, h.AppId);
                EntryApi.Reopen(tx, id, u.Login());
                if (take.Count > 0) EntryApi.ReleaseAuthor(tx, id, u.Login());
                tx.Audit(u.Login(), "Applikationen aus Tickets bestätigt", $"Release #{id} {release}: " + string.Join("; ",
                    take.Select(h => $"+ {h.Name} (aus {h.Column} «{h.Matched}», {string.Join(" ", h.Tickets)})")));
                return Results.Ok(new { linked = take.Count });
            });
        }).RequireAuthorization(Roles.Author);

        app.MapPut("/api/app-suggestions/columns", (AppSuggestColumnsIn input, ClaimsPrincipal u, Db db) => db.Write(tx =>
        {
            var cols = AppSuggest.ParseColumns(input.Columns ?? "");
            if (cols.Length > 10 || cols.Any(c => c.Length > 100)) return Results.BadRequest("Höchstens 10 Spalten, je höchstens 100 Zeichen");
            tx.SetSetting(AppSuggest.SettingKey, string.Join(", ", cols));
            tx.Audit(u.Login(), "Zuordnungsspalten für Applikationen geändert", cols.Length > 0 ? string.Join(", ", cols) : "automatisch erkennen");
            return Results.Ok();
        })).RequireAuthorization(Roles.Admin);
    }
}
