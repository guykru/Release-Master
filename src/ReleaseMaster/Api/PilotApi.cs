using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record PilotTakeIn(string[]? Keys);
public sealed record PilotSkipIn(string? Key, bool? Never);
public sealed record PilotKeyIn(string? Key);
public sealed record FillIn(string? Field);
public sealed record SpecialTestIn(string? Hint);
public sealed record NumberIn(string? Number);

/// <summary>Autopilot im Cockpit: Vorschläge übernehmen oder auslassen, Gelerntes, Ein-Klick-Lösungen, Hypercare, Wochen-Briefing.</summary>
public static class PilotApi
{
    /// <summary>Was das Cockpit über den Autopiloten zeigt. Leser sehen Risiken und Hypercare, aber keine Vorschläge.</summary>
    public static object Cockpit(Db db, IConfiguration cfg, ReleaseRow r, List<Entry> entries, Gate[] gates, ClaimsPrincipal u)
    {
        var now = AppClock.UtcNow;
        var work = u.IsInRole(Roles.Author) || u.IsInRole(Roles.Reviewer) || u.IsInRole(Roles.Approver) || u.IsInRole(Roles.Admin);
        var simple = Workflow.IsSimple(db);
        return new
        {
            inbox = work && u.IsInRole(Roles.Author) ? PilotInboxes.For(db, r, now) : null,
            goList = work ? GoList.For(db, cfg, r, entries, gates, u, AppClock.DateOf(now)) : null,
            warnings = simple ? [] : History.For(db, cfg, r, entries, u, now),
            hypercare = simple ? null : Hypercare.For(db, r, now),
        };
    }

    private static bool Archived(Db db, long id) => db.Query("SELECT archived_at FROM releases WHERE id=$a", x => x.GetString(0), id).FirstOrDefault() is { Length: > 0 };

    public static void Map(WebApplication app)
    {
        app.MapPost("/api/releases/{id:long}/pilot/take", (long id, PilotTakeIn input, ClaimsPrincipal u, Db db) =>
        {
            var r = ReleaseApi.Get(db, id);
            if (r is null) return Results.NotFound();
            if (r.Status == Statuses.Approved) return Http.Fail(409, "Das Release ist freigegeben. Neue Einträge öffnen es wieder; bitte einzeln ergänzen.");
            if (Archived(db, id)) return Http.Fail(409, "Das Release ist archiviert.");
            var keys = (input.Keys ?? []).Where(k => !string.IsNullOrWhiteSpace(k) && k.Length <= 200).Distinct().Take(500).ToArray();
            if (keys.Length == 0) return Results.BadRequest("Welche Vorschläge?");
            return Results.Ok(new { created = PilotInboxes.Take(db, id, keys, u.Login()) });
        }).RequireAuthorization(Roles.Author);

        app.MapPost("/api/releases/{id:long}/pilot/skip", (long id, PilotSkipIn input, ClaimsPrincipal u, Db db) =>
        {
            var r = ReleaseApi.Get(db, id);
            if (r is null) return Results.NotFound();
            if (Archived(db, id)) return Http.Fail(409, "Das Release ist archiviert.");
            if (string.IsNullOrWhiteSpace(input.Key) || input.Key.Length > 200) return Results.BadRequest("Welcher Vorschlag?");
            return PilotInboxes.Skip(db, r, input.Key, input.Never == true, u.Login()) is { } never ? Results.Ok(new { never }) : Http.Fail(404, "Diesen Vorschlag gibt es nicht mehr.");
        }).RequireAuthorization(Roles.Author);

        app.MapPost("/api/releases/{id:long}/pilot/restore", (long id, PilotKeyIn input, ClaimsPrincipal u, Db db) =>
        {
            if (ReleaseApi.Get(db, id) is null) return Results.NotFound();
            if (Archived(db, id)) return Http.Fail(409, "Das Release ist archiviert.");
            if (string.IsNullOrWhiteSpace(input.Key) || input.Key.Length > 200) return Results.BadRequest("Welcher Vorschlag?");
            PilotInboxes.Restore(db, id, input.Key, u.Login());
            return Results.Ok();
        }).RequireAuthorization(Roles.Author);

        // Gelerntes für den Kunden des Release: ansehen und vergessen.
        app.MapGet("/api/releases/{id:long}/pilot/learned", (long id, Db db) =>
        {
            var r = ReleaseApi.Get(db, id);
            if (r is null) return Results.NotFound();
            return Results.Ok(new
            {
                customer = r.Customer,
                rules = PilotLearn.Rules(db, r.Customer).Select(x => new { key = x.Key, text = PilotLearn.Text(x.Rule), by = x.Rule.By, at = x.Rule.At }),
            });
        }).RequireAuthorization(AuthSetup.WorkPolicy);

        app.MapPost("/api/releases/{id:long}/pilot/forget", (long id, PilotKeyIn input, ClaimsPrincipal u, Db db) =>
        {
            var r = ReleaseApi.Get(db, id);
            if (r is null) return Results.NotFound();
            return PilotLearn.Forget(db, r.Customer, input.Key ?? "", u.Login()) ? Results.Ok() : Http.Fail(404, "Diese Regel gibt es nicht.");
        }).RequireAuthorization(Roles.Author);

        // Ein leeres Feld mit dem Vorschlag aus Heat oder der Applikationsliste füllen (wie im Formular mit «Übernehmen»).
        app.MapPost("/api/entries/{id:long}/fill", (long id, FillIn input, ClaimsPrincipal u, Db db) =>
        {
            var user = u.Login();
            if (input.Field is not { } field || !GoList.FillColumns.TryGetValue(field, out var column)) return Results.BadRequest("Unbekanntes Feld");
            return db.Write(tx =>
            {
                var e = tx.Read($"SELECT {Entry.Columns} FROM entries WHERE id=$a", Entry.Read, id).FirstOrDefault();
                if (e is null) return Results.NotFound();
                if (e.LockedFor(user, AppClock.UtcNow)) return Http.Fail(423, $"{e.LockedBy} bearbeitet den Eintrag gerade.");
                if (tx.Scalar("SELECT archived_at FROM releases WHERE id=$a", e.ReleaseId) is not "") return Http.Fail(409, "Das Release ist archiviert.");
                if (GoList.Fields(e)[field].Trim().Length > 0) return Results.Ok(new { rev = e.Rev, filled = false });
                var p = Prefill.ForEntry(db, e.Id, e.ReleaseId, GoList.Fields(e)).FirstOrDefault(x => x.Field == field);
                if (p is null) return Http.Fail(409, "Dafür gibt es keinen Vorschlag mehr. Bitte im Eintrag ergänzen.");
                var check = Limits.Check(new EntryIn(field == "category" ? p.Value : null, null, null, null, null,
                    ImpactLevel: field == "impactLevel" ? p.Value : null, Downtime: field == "downtime" ? p.Value : null, Rollback: field == "rollback" ? p.Value : null));
                if (check is not null) return Http.Fail(400, check);
                // Nur Leeres füllen; Leerzeichen gelten als leer (wie oben). Ohne Änderung kein Audit und keine Wiedereröffnung.
                if (tx.Exec($"UPDATE entries SET {column}=$a, rev=rev+1, status=CASE WHEN status=$b THEN $c ELSE status END WHERE id=$d AND rev=$e AND trim({column})=''",
                    p.Value, Statuses.Approved, Statuses.Review, id, e.Rev) == 0)
                    return Results.Ok(new { rev = e.Rev, filled = false });
                tx.InsertIgnore("authors", ["release_id", "entry_id", "user"], ["release_id", "entry_id", "user"], e.ReleaseId, id, user);
                EntryApi.Snapshot(tx, id, user);
                EntryApi.Reopen(tx, e.ReleaseId, user);
                tx.Audit(user, "Eintrag geändert", $"Eintrag #{id}, Revision {e.Rev + 1}, {p.Label} übernommen: «{p.Value}» ({p.From})"
                    + (e.Status == Statuses.Approved ? $", Freigabe aufgehoben: {Statuses.Approved} → {Statuses.Review}" : ""));
                return Results.Ok(new { rev = e.Rev + 1, filled = true });
            });
        }).RequireAuthorization(Roles.Author);

        // «Speziell testen» mit Hinweis setzen, z. B. wegen früherer Probleme mit derselben Applikation.
        app.MapPost("/api/entries/{id:long}/special-test", (long id, SpecialTestIn input, ClaimsPrincipal u, Db db, Notifier notifier, IConfiguration cfg, HttpContext ctx) =>
        {
            var user = u.Login();
            var hint = (input.Hint ?? "").Trim();
            if (hint.Length > Limits.TestHint) return Results.BadRequest($"Testhinweis ist länger als {Limits.TestHint} Zeichen");
            var reopened = false;
            var result = db.Write(tx =>
            {
                var e = tx.Read($"SELECT {Entry.Columns} FROM entries WHERE id=$a", Entry.Read, id).FirstOrDefault();
                if (e is null) return Results.NotFound();
                if (e.LockedFor(user, AppClock.UtcNow)) return Http.Fail(423, $"{e.LockedBy} bearbeitet den Eintrag gerade.");
                if (tx.Scalar("SELECT archived_at FROM releases WHERE id=$a", e.ReleaseId) is not "") return Http.Fail(409, "Das Release ist archiviert.");
                if (e.SpecialTest) return Results.Ok(new { rev = e.Rev });
                var text = e.TestHint.Length > 0 ? e.TestHint : hint;
                tx.Exec("UPDATE entries SET special_test=1, test_hint=$a, rev=rev+1, status=CASE WHEN status=$b THEN $c ELSE status END WHERE id=$d",
                    text, Statuses.Approved, Statuses.Review, id);
                tx.InsertIgnore("authors", ["release_id", "entry_id", "user"], ["release_id", "entry_id", "user"], e.ReleaseId, id, user);
                EntryApi.Snapshot(tx, id, user);
                EntryApi.Reopen(tx, e.ReleaseId, user);
                tx.Audit(user, "Eintrag geändert", $"Eintrag #{id}, Revision {e.Rev + 1}, als «speziell testen» markiert" + (text.Length > 0 ? $", mit Testhinweis ({text.Length} Zeichen)" : "")
                    + (e.Status == Statuses.Approved ? $", Freigabe aufgehoben: {Statuses.Approved} → {Statuses.Review}" : ""));
                reopened = e.Status == Statuses.Approved;
                return Results.Ok(new { rev = e.Rev + 1 });
            });
            if (reopened) EntryApi.ReviewAgain(notifier, db, cfg, ctx, u, [id]);
            return result;
        }).RequireAuthorization(Roles.Author);

        app.MapPost("/api/releases/{id:long}/hypercare/dismiss", (long id, NumberIn input, ClaimsPrincipal u, Db db) =>
        {
            if (ReleaseApi.Get(db, id) is null) return Results.NotFound();
            if (Archived(db, id)) return Http.Fail(409, "Das Release ist archiviert.");
            var n = (input.Number ?? "").Trim();
            if (n.Length == 0 || n.Length > 40) return Results.BadRequest("Welcher Incident?");
            Hypercare.Dismiss(db, id, n, u.Login());
            return Results.Ok();
        }).RequireAuthorization(Roles.Author);

        app.MapGet("/api/me/briefing", (ClaimsPrincipal u, Db db, IConfiguration cfg) =>
            Results.Ok(new { items = Briefing.For(db, cfg, u, AppClock.UtcNow) })).RequireAuthorization(AuthSetup.WorkPolicy);
    }
}

/// <summary>Merkt sich jede Stunde neue Vorschläge des Autopiloten (für «Neu seit gestern» und das Briefing).</summary>
public sealed class PilotScheduler(Db db, ILogger<PilotScheduler> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try
            {
                var n = PilotInboxes.ScanAll(db, AppClock.UtcNow);
                if (n > 0) log.LogInformation("Autopilot: {Count} neue Vorschläge", n);
            }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "Autopilot-Lauf fehlgeschlagen"); }
        } while (await timer.WaitForNextTickAsync(stop));
    }
}
