using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record StepIn(string? Time, string? Title, string? Who, bool Ponr);
public sealed record StepsIn(StepIn[]? Steps);
public sealed record CopyStepsIn(long From);
public sealed record HypercareIn(string? Until, string? Contact);

/// <summary>
/// Der Go-Live-Tag: Ablaufplan mit Uhrzeit und Person, «Point of no Return», Rollback-Entscheid mit Grund, Hypercare danach.
/// Empfänger sehen den Stand über ihren persönlichen Link.
/// </summary>
public static class LiveApi
{
    public const string Running = "Läuft", Done = "Abgeschlossen", RolledBack = "Zurückgerollt";
    public const int MaxSteps = 40;

    public sealed record Step(long Id, int Position, string Time, string Title, string Who, bool Ponr, string DoneAt, string DoneBy);
    public sealed record State(string Live, string StartedAt, string EndedAt, string RollbackReason, string HypercareUntil, string HypercareContact);

    public static List<Step> Steps(Db db, long id) => db.Query(
        "SELECT id, position, time, title, who, ponr, done_at, done_by FROM golive_steps WHERE release_id=$a ORDER BY position",
        r => new Step(r.GetInt64(0), r.GetInt32(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt64(5) != 0, r.GetString(6), r.GetString(7)), id);

    public static State StateOf(Db db, long id) => db.Query(
        "SELECT live_state, live_started_at, live_ended_at, rollback_reason, hypercare_until, hypercare_contact FROM releases WHERE id=$a",
        r => new State(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)), id).Single();

    /// <summary>Der Point of no Return ist überschritten, sobald ein Schritt ab der Markierung erledigt ist.</summary>
    public static bool PastPonr(IReadOnlyList<Step> steps)
    {
        var i = steps.ToList().FindIndex(s => s.Ponr);
        return i >= 0 && steps.Skip(i).Any(s => s.DoneAt.Length > 0);
    }

    /// <summary>Der Einführungstag ist erledigt: abgeschlossen oder zurückgerollt.</summary>
    public static bool Ended(string live) => live is Done or RolledBack;

    /// <summary>Text für Empfänger, null solange der Go-Live nicht begonnen hat.</summary>
    public static object? Public(State s, string window)
    {
        var (title, text) = s.Live switch
        {
            Running => ("Wartung läuft", "Die Einführung läuft" + (window.Length > 0 ? ", geplant " + window : "") + ". Einzelne Systeme sind in dieser Zeit nicht verfügbar."),
            Done => ("Einführung abgeschlossen", "Alle Systeme sind wieder verfügbar."),
            RolledBack => ("Einführung verschoben", "Die Einführung wurde abgebrochen, der bisherige Stand läuft wieder. Ein neuer Termin folgt."),
            _ => ("", ""),
        };
        if (title.Length == 0) return null;
        return new { state = s.Live, title, text, hypercareUntil = s.HypercareUntil, hypercareContact = s.HypercareContact };
    }

    private static bool Time(string s) => TimeOnly.TryParseExact(s, "HH:mm", out _);
    private static bool Lead(ClaimsPrincipal u) => u.IsInRole(Roles.Author) || u.IsInRole(Roles.Approver);
    private static string Now => AppClock.UtcNow.ToString("o");

    /// <summary>Neuer Termin: der Go-Live beginnt von vorn (ausser er läuft gerade).</summary>
    internal static void ResetForNewDate(Db.Tx tx, long id)
    {
        if (tx.Exec("UPDATE releases SET live_state='', live_started_at='', live_ended_at='', rollback_reason='' WHERE id=$a AND live_state<>'' AND live_state<>$b", id, Running) > 0)
            tx.Exec("UPDATE golive_steps SET done_at='', done_by='' WHERE release_id=$a", id);
        // Die Nachbetrachtung gehört zum alten Termin: Für den neuen wird sie neu beantwortet (sonst gälte das Release
        // sofort als nachbetrachtet, liesse sich archivieren und zählte weiter als zurückgerollt).
        // Ihr Text bleibt im Audit-Trail: Probleme und Lehre des ersten Anlaufs gehen sonst verloren.
        var old = tx.Read("SELECT review_result, review_issues, review_lesson, review_by, review_at FROM releases WHERE id=$a AND review_result<>'' AND live_state<>$b",
            r => (Result: r.GetString(0), Issues: r.GetString(1), Lesson: r.GetString(2), By: r.GetString(3), At: r.GetString(4)), id, Running).FirstOrDefault();
        if (old.Result is null) return;
        tx.Exec("UPDATE releases SET review_result='', review_issues='', review_lesson='', review_by='', review_at='' WHERE id=$a", id);
        tx.Audit("System", "Nachbetrachtung zurückgesetzt", $"Release #{id}: neuer Termin, die Nachbetrachtung wird nach der Einführung neu beantwortet. "
            + $"Bisher ({old.By}, {old.At}): {old.Result}"
            + (old.Issues.Length > 0 ? $" · Probleme: {old.Issues}" : "") + (old.Lesson.Length > 0 ? $" · Lehre: {old.Lesson}" : ""));
    }

    private static void Insert(Db.Tx tx, long id, IEnumerable<(string Time, string Title, string Who, bool Ponr)> steps)
    {
        tx.Exec("DELETE FROM golive_steps WHERE release_id=$a", id);
        var i = 0;
        foreach (var s in steps)
            tx.Exec("INSERT INTO golive_steps(release_id, position, time, title, who, ponr) VALUES($a,$b,$c,$d,$e,$f)", id, i++, s.Time, s.Title, s.Who, s.Ponr ? 1 : 0);
    }

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/releases/{id:long}/live", (long id, Db db) =>
        {
            if (ReleaseApi.Get(db, id) is null) return Results.NotFound();
            var steps = Steps(db, id);
            // Vorlage: der Ablauf des jüngsten anderen Release mit derselben Applikation, sonst desselben Kunden.
            var template = db.Query("""
                SELECT r.id, r.name FROM releases r
                WHERE r.id <> $a AND EXISTS (SELECT 1 FROM golive_steps s WHERE s.release_id = r.id)
                ORDER BY CASE WHEN EXISTS (SELECT 1 FROM release_apps x WHERE x.release_id = r.id AND x.app_id IN (SELECT app_id FROM release_apps WHERE release_id = $a)) THEN 1 ELSE 0 END DESC,
                         CASE WHEN r.customer = (SELECT customer FROM releases WHERE id = $a) THEN 1 ELSE 0 END DESC, r.planned DESC, r.id DESC
                LIMIT 1
                """, r => new { id = r.GetInt64(0), name = r.GetString(1) }, id).FirstOrDefault();
            return Results.Ok(new { live = StateOf(db, id), steps, pastPonr = PastPonr(steps), template });
        }).RequireAuthorization(AuthSetup.WorkPolicy);

        app.MapPut("/api/releases/{id:long}/live/steps", (long id, StepsIn input, ClaimsPrincipal u, Db db) =>
        {
            var steps = (input.Steps ?? []).Select(s => (Time: s.Time?.Trim() ?? "", Title: s.Title?.Trim() ?? "", Who: s.Who?.Trim() ?? "", s.Ponr)).ToList();
            if (steps.Count > MaxSteps) return Results.BadRequest($"Höchstens {MaxSteps} Schritte");
            if (steps.Any(s => s.Title.Length == 0 || s.Title.Length > Limits.Title || s.Who.Length > Limits.Name)) return Results.BadRequest("Jeder Schritt braucht eine Bezeichnung (höchstens 300 Zeichen)");
            if (steps.Any(s => !Time(s.Time))) return Results.BadRequest("Uhrzeit im Format HH:MM angeben, z. B. 06:00");
            if (steps.Count(s => s.Ponr) > 1) return Results.BadRequest("Es gibt nur einen Point of no Return");
            return db.Write(tx =>
            {
                var live = tx.Scalar("SELECT live_state FROM releases WHERE id=$a", id) as string;
                if (live is null) return Results.NotFound();
                if (live == Running) return Http.Fail(409, "Der Ablauf läuft gerade und lässt sich nicht mehr ändern.");
                // Nach dem Go-Live ist der Ablauf mit Zeiten und Namen ein Nachweis. Ein neuer Termin setzt ihn zurück.
                if (live.Length > 0) return Http.Fail(409, "Der Go-Live ist abgeschlossen. Der Ablauf bleibt als Nachweis unverändert.");
                Insert(tx, id, steps);
                tx.Audit(u.Login(), "Go-Live-Ablauf geändert", $"Release #{id}, {steps.Count} Schritte");
                return Results.Ok();
            });
        }).RequireAuthorization(Roles.Author);

        app.MapPost("/api/releases/{id:long}/live/copy", (long id, CopyStepsIn input, ClaimsPrincipal u, Db db) =>
        {
            var from = Steps(db, input.From);
            if (from.Count == 0) return Results.BadRequest("Dieses Release hat keinen Ablauf zum Übernehmen.");
            return db.Write(tx =>
            {
                var live = tx.Scalar("SELECT live_state FROM releases WHERE id=$a", id) as string;
                if (live is null) return Results.NotFound();
                if (live == Running) return Http.Fail(409, "Der Ablauf läuft gerade und lässt sich nicht mehr ändern.");
                // Nach dem Go-Live ist der Ablauf mit Zeiten und Namen ein Nachweis. Ein neuer Termin setzt ihn zurück.
                if (live.Length > 0) return Http.Fail(409, "Der Go-Live ist abgeschlossen. Der Ablauf bleibt als Nachweis unverändert.");
                Insert(tx, id, from.Select(s => (s.Time, s.Title, s.Who, s.Ponr)));
                tx.Audit(u.Login(), "Go-Live-Ablauf übernommen", $"Release #{id} aus Release #{input.From}, {from.Count} Schritte");
                return Results.Ok();
            });
        }).RequireAuthorization(Roles.Author);

        app.MapPut("/api/releases/{id:long}/live/hypercare", (long id, HypercareIn input, ClaimsPrincipal u, Db db) =>
        {
            var until = input.Until?.Trim() ?? "";
            var contact = input.Contact?.Trim() ?? "";
            if (until.Length > 0 && !DateOnly.TryParseExact(until, "yyyy-MM-dd", out _)) return Results.BadRequest("Datum im Format JJJJ-MM-TT angeben");
            if (contact.Length > Limits.Name) return Results.BadRequest($"Ansprechperson ist länger als {Limits.Name} Zeichen");
            return db.Write(tx =>
            {
                if (tx.Exec("UPDATE releases SET hypercare_until=$a, hypercare_contact=$b WHERE id=$c", until, contact, id) == 0) return Results.NotFound();
                tx.Audit(u.Login(), "Hypercare geplant", $"Release #{id}: bis {(until.Length > 0 ? until : "offen")}, Ansprechperson {(contact.Length > 0 ? contact : "offen")}");
                return Results.Ok();
            });
        }).RequireAuthorization(Roles.Author);

        app.MapPost("/api/releases/{id:long}/live/start", (long id, ClaimsPrincipal u, Db db) =>
        {
            if (!Lead(u)) return Results.Forbid();
            return db.Write(tx =>
            {
                var r = ReleaseApi.Get(db, id);
                if (r is null) return Results.NotFound();
                if (r.Status != Statuses.Approved) return Http.Fail(409, "Der Go-Live beginnt erst nach dem Go.");
                if (Workflow.OnlySimplySealed(db, id)) return Http.Fail(409, Workflow.NeedsApproval);
                var live = (string)tx.Scalar("SELECT live_state FROM releases WHERE id=$a", id)!;
                if (live.Length > 0) return Http.Fail(409, "Der Go-Live hat schon begonnen.");
                if ((long)tx.Scalar("SELECT COUNT(*) FROM golive_steps WHERE release_id=$a", id)! == 0) return Http.Fail(409, "Zuerst den Ablauf erfassen.");
                tx.Exec("UPDATE releases SET live_state=$a, live_started_at=$b WHERE id=$c", Running, Now, id);
                tx.Audit(u.Login(), "Go-Live gestartet", $"Release #{id}");
                return Results.Ok();
            });
        });

        app.MapPost("/api/releases/{id:long}/live/steps/{sid:long}/done", (long id, long sid, ClaimsPrincipal u, Db db) =>
        {
            if (!Lead(u)) return Results.Forbid();
            return db.Write(tx =>
            {
                var live = tx.Scalar("SELECT live_state FROM releases WHERE id=$a", id) as string;
                if (live is null) return Results.NotFound();
                if (live != Running) return Http.Fail(409, "Der Go-Live läuft nicht.");
                // Nur der nächste offene Schritt: der Ablauf bleibt in der Reihenfolge nachvollziehbar.
                var next = tx.Read("SELECT id, title FROM golive_steps WHERE release_id=$a AND done_at='' ORDER BY position LIMIT 1", x => (x.GetInt64(0), x.GetString(1)), id).FirstOrDefault();
                if (next.Item1 != sid) return Http.Fail(409, "Bitte die Schritte der Reihe nach abhaken.");
                tx.Exec("UPDATE golive_steps SET done_at=$a, done_by=$b WHERE id=$c", Now, u.Login(), sid);
                tx.Audit(u.Login(), "Go-Live-Schritt erledigt", $"Release #{id}: {next.Item2}");
                if ((long)tx.Scalar("SELECT COUNT(*) FROM golive_steps WHERE release_id=$a AND done_at=''", id)! == 0)
                {
                    tx.Exec("UPDATE releases SET live_state=$a, live_ended_at=$b WHERE id=$c", Done, Now, id);
                    tx.Audit(u.Login(), "Go-Live abgeschlossen", $"Release #{id}");
                }
                return Results.Ok();
            });
        });

        app.MapPost("/api/releases/{id:long}/live/rollback", (long id, ReasonIn input, ClaimsPrincipal u, Db db) =>
        {
            if (!Lead(u)) return Results.Forbid();
            var reason = input.Reason?.Trim() ?? "";
            if (reason.Length < 5) return Results.BadRequest("Bitte den Grund für den Rollback angeben.");
            if (reason.Length > Limits.Text) return Results.BadRequest($"Begründung ist länger als {Limits.Text} Zeichen");
            return db.Write(tx =>
            {
                var live = tx.Scalar("SELECT live_state FROM releases WHERE id=$a", id) as string;
                if (live is null) return Results.NotFound();
                // Ein Rollback bleibt auch nach einer Änderung am Release möglich: im Notfall zählt, dass der alte Stand zurückkommt.
                if (live != Running) return Http.Fail(409, "Ein Rollback geht nur, solange der Go-Live läuft.");
                var past = PastPonr(Steps(db, id));
                tx.Exec("UPDATE releases SET live_state=$a, live_ended_at=$b, rollback_reason=$c WHERE id=$d", RolledBack, Now, reason, id);
                tx.Audit(u.Login(), "Rollback ausgelöst", $"Release #{id}{(past ? " nach dem Point of no Return" : "")}: {reason}");
                // Schon übernommene Versionen gelten nach dem Rollback nicht mehr: zurück auf den Stand davor.
                var (_, unknown) = VersionTakeover.Reset(tx, id, tx.Scalar("SELECT name FROM releases WHERE id=$a", id) as string ?? "", "zurückgerollt (Go-Live)", u.Login());
                // Ohne passenden Versionsverlauf (z. B. vor Schema 18 übernommen) bleibt die Version stehen: sagen, welche.
                return Results.Ok(new { unknown });
            });
        });
    }
}
