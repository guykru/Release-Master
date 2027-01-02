using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record MoveIn(string? Status, string? Reason = null, long? Rev = null);
public sealed record ApproveIn(string? Reason);
public sealed record CommentIn(string? Text);

public static class EntryApi
{
    public static object Dto(Entry e, long comments = 0)
    {
        var locked = e.LockedFor("", AppClock.UtcNow) ? e.LockedBy : "";
        return new
        {
            e.Id, e.ReleaseId, e.Status, e.Category, e.Title, e.Description, e.TextBusiness, e.TextTech, e.Impact, e.Reference,
            e.Owner, e.TestEvidence, e.Rollback, e.ImpactLevel, e.Downtime, e.Rev, e.Risk, e.TextMgmt,
            e.CabException, e.CabExceptionBy, e.CabExceptionAt, e.SpecialTest, e.TestHint, e.Origin, e.ConfirmedBy, e.ConfirmedAt,
            gaps = Completeness.Gaps(e), comments, lockedBy = locked,
        };
    }

    private static readonly System.Text.Json.JsonSerializerOptions HistoryJson = new() { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };

    /// <summary>Momentaufnahme für die Zeitreise. Liest den Stand innerhalb der laufenden Änderung.</summary>
    public static void Snapshot(Db.Tx tx, long entryId, string user, bool deleted = false)
    {
        var e = tx.Read($"SELECT {Entry.Columns} FROM entries WHERE id=$a", Entry.Read, entryId).FirstOrDefault();
        if (e is null) return;
        tx.Exec("INSERT INTO entry_history(entry_id, release_id, ts, user, deleted, content) VALUES($a,$b,$c,$d,$e,$f)",
            entryId, e.ReleaseId, AppClock.UtcNow.ToString("o"), user, deleted ? 1 : 0,
            System.Text.Json.JsonSerializer.Serialize(new { status = e.Status, entry = Seal.From(e) }, HistoryJson));
    }

    internal static Entry? Get(Db db, long id) => db.Query($"SELECT {Entry.Columns} FROM entries WHERE id=$a", Entry.Read, id).FirstOrDefault();

    /// <summary>Änderung am Release selbst (Applikationen, Zielversion, Termin): Auch sie gehört zur versiegelten Fassung,
    /// wer sie macht, hat mitgeschrieben (Eintrag 0) und fällt unter die Regel «Wer mitgeschrieben hat, gibt nicht frei».</summary>
    internal static void ReleaseAuthor(Db.Tx tx, long releaseId, string user) => Author(tx, releaseId, 0, user);

    private static void Author(Db.Tx tx, long releaseId, long entryId, string user) =>
        tx.InsertIgnore("authors", ["release_id", "entry_id", "user"], ["release_id", "entry_id", "user"], releaseId, entryId, user);

    /// <summary>Nach einer Änderung an einem freigegebenen Release braucht es eine neue Freigabe.</summary>
    internal static void Reopen(Db.Tx tx, long releaseId, string user)
    {
        if (tx.Exec("UPDATE releases SET status=$a WHERE id=$b AND status=$c", Statuses.Draft, releaseId, Statuses.Approved) > 0)
            tx.Audit(user, "Release wieder geöffnet", $"Release #{releaseId}, die Änderung braucht eine neue Freigabe");
    }

    /// <summary>Legt einen Eintrag an, mit Autor, Momentaufnahme und Audit. <c>null</c>, wenn es das Release nicht gibt.
    /// Die Eingabe muss vorher mit <see cref="Limits.Check"/> geprüft sein.</summary>
    internal static long? Create(Db.Tx tx, long releaseId, EntryIn e, string user, string auditDetail)
    {
        if (tx.Scalar("SELECT 1 FROM releases WHERE id=$a", releaseId) is null) return null;
        var eid = tx.Insert("""
            INSERT INTO entries(release_id, category, title, description, impact, reference, owner, test_evidence, rollback,
              impact_level, downtime, text_business, text_tech, text_mgmt)
            VALUES($a,$b,$c,$d,$e,$f,$g,$h,$i,$j,$k,$l,$m,$n)
            """, releaseId, e.Category ?? Limits.Categories[0], e.Title ?? "", e.Description ?? "", e.Impact ?? "", e.Reference ?? "",
            e.Owner ?? "", e.TestEvidence ?? "", e.Rollback ?? "", e.ImpactLevel ?? "", e.Downtime ?? "", e.TextBusiness ?? "", e.TextTech ?? "", e.TextMgmt ?? "");
        Author(tx, releaseId, eid, user);
        SetCabException(tx, eid, "", e.CabException, user);
        SetSpecialTest(tx, eid, false, "", e.SpecialTest, e.TestHint);
        Snapshot(tx, eid, user);
        Reopen(tx, releaseId, user);
        tx.Audit(user, "Eintrag hinzugefügt", $"{auditDetail}, Eintrag #{eid}");
        return eid;
    }

    /// <summary>Setzt oder entfernt die Ausnahme «ohne CAB-Freigabe» mit Begründung, Person und Zeit, und schreibt sie in den Audit-Trail.
    /// <paramref name="reason"/> null lässt alles unverändert.</summary>
    internal static void SetCabException(Db.Tx tx, long entryId, string current, string? reason, string user)
    {
        if (reason is null) return;
        reason = reason.Trim();
        if (reason == current.Trim()) return;
        tx.Exec("UPDATE entries SET cab_exception=$a, cab_exception_by=$b, cab_exception_at=$c WHERE id=$d",
            reason, reason.Length > 0 ? user : "", reason.Length > 0 ? AppClock.UtcNow.ToString("o") : "", entryId);
        tx.Audit(user, reason.Length > 0 ? "Ausnahme ohne CAB-Freigabe gesetzt" : "Ausnahme ohne CAB-Freigabe aufgehoben",
            $"Eintrag #{entryId}" + (reason.Length > 0 ? $", Begründung: {reason}" : ""));
    }

    /// <summary>Setzt «speziell zu testen» und den Testhinweis. null lässt den jeweiligen Wert unverändert; ohne Häkchen bleibt kein Hinweis stehen.</summary>
    internal static void SetSpecialTest(Db.Tx tx, long entryId, bool current, string currentHint, bool? on, string? hint)
    {
        var flag = on ?? current;
        var text = flag ? (hint ?? currentHint).Trim() : "";
        if (flag == current && text == currentHint) return;
        tx.Exec("UPDATE entries SET special_test=$a, test_hint=$b WHERE id=$c", flag ? 1 : 0, text, entryId);
    }

    /// <summary>Gibt einem Eintrag einen neuen Titel, wie beim Speichern im Formular: neue Revision, Momentaufnahme, Audit,
    /// eine Freigabe wird aufgehoben. Gibt false zurück, wenn jemand anderes den Eintrag gerade bearbeitet.</summary>
    internal static bool Retitle(Db.Tx tx, Entry cur, string title, string user, string why)
    {
        if (cur.LockedFor(user, AppClock.UtcNow) || cur.Title == title) return false;
        tx.Exec("UPDATE entries SET title=$a, rev=rev+1, status=CASE WHEN status=$b THEN $c ELSE status END WHERE id=$d",
            title, Statuses.Approved, Statuses.Review, cur.Id);
        Author(tx, cur.ReleaseId, cur.Id, user);
        Snapshot(tx, cur.Id, user);
        Reopen(tx, cur.ReleaseId, user);
        var back = cur.Status == Statuses.Approved;
        tx.Audit(user, "Eintrag geändert", $"Eintrag #{cur.Id}, Revision {cur.Rev + 1}, {why}: «{cur.Title}» → «{title}»"
            + (back ? $", Freigabe aufgehoben: {Statuses.Approved} → {Statuses.Review}" : ""));
        return true;
    }

    /// <summary>Eine Freigabe wurde durch eine Änderung aufgehoben: Prüfer erfahren es wie beim Verschieben auf «In Prüfung».</summary>
    internal static void ReviewAgain(Notifier notifier, Db d, IConfiguration cfg, HttpContext ctx, ClaimsPrincipal u, IEnumerable<long> entryIds)
    {
        foreach (var id in entryIds) notifier.ReviewWaiting(d, id, u.Login(), u.Display(), DistributionApi.BaseUrl(d, cfg, ctx), again: true);
    }

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/releases/{id:long}/entries", (long id, Db d) =>
            ReleaseApi.Get(d, id) is null ? Results.NotFound() : Results.Ok(ReleaseApi.Entries(d, id).Select(e => Dto(e))));

        app.MapPost("/api/releases/{id:long}/entries", (long id, EntryIn e, ClaimsPrincipal u, Db d) =>
        {
            if (Limits.Check(e) is { } error) return Results.BadRequest(error);
            var eid = d.Write(tx => Create(tx, id, e, u.Login(), $"Release #{id}"));
            return eid is null ? Results.NotFound() : Results.Ok(new { id = eid });
        }).RequireAuthorization(Roles.Author);

        // Speichern nur auf dem Stand, den man gelesen hat (rev). Sonst 409 mit dem aktuellen Stand.
        app.MapPut("/api/entries/{id:long}", (long id, EntryIn e, ClaimsPrincipal u, Db d, Notifier notifier, IConfiguration cfg, HttpContext ctx) =>
        {
            if (Limits.Check(e) is { } error) return Results.BadRequest(error);
            if (e.Rev is null) return Results.BadRequest("Revision fehlt");
            var user = u.Login();
            var reopened = false;
            var result = d.Write(tx =>
            {
                var cur = Get(d, id);
                if (cur is null) return Results.NotFound();
                if (cur.LockedFor(user, AppClock.UtcNow)) return Http.Fail(423, $"{cur.LockedBy} bearbeitet diesen Eintrag gerade.");
                if (cur.Rev != e.Rev) return Results.Json(new { message = "Jemand hat den Eintrag inzwischen geändert.", current = Dto(cur) }, statusCode: 409);
                tx.Exec("""
                    UPDATE entries SET category=$a, title=$b, description=$c, impact=$d, reference=$e, owner=$f, test_evidence=$g,
                      rollback=$h, impact_level=$i, downtime=$j, text_business=$k, text_tech=$l, text_mgmt=$m, rev=rev+1,
                      status=CASE WHEN status=$o THEN $p ELSE status END WHERE id=$n
                    """, e.Category ?? Limits.Categories[0], e.Title ?? "", e.Description ?? "", e.Impact ?? "", e.Reference ?? "",
                    e.Owner ?? "", e.TestEvidence ?? "", e.Rollback ?? "", e.ImpactLevel ?? "", e.Downtime ?? "", e.TextBusiness ?? "", e.TextTech ?? "",
                    e.TextMgmt ?? cur.TextMgmt, id, Statuses.Approved, Statuses.Review);
                Author(tx, cur.ReleaseId, id, user);
                // Korrekturen an Vorschlägen des Autopiloten merkt er sich für das nächste Mal (pro Kunde und Applikation).
                PilotLearn.LearnFromEdit(tx, cur, e, user);
                SetCabException(tx, id, cur.CabException, e.CabException, user);
                SetSpecialTest(tx, id, cur.SpecialTest, cur.TestHint, e.SpecialTest, e.TestHint);
                // Wer einen Vorschlag des Autopiloten im Formular speichert, hat ihn angesehen: gilt als bestätigt.
                var confirms = cur.Unconfirmed && e.Confirm == true;
                if (confirms) tx.Exec("UPDATE entries SET confirmed_by=$a, confirmed_at=$b WHERE id=$c", user, AppClock.UtcNow.ToString("o"), id);
                Snapshot(tx, id, user);
                Reopen(tx, cur.ReleaseId, user);
                // Was geprüft wurde, ist nicht mehr das, was jetzt dasteht: der Eintrag geht zurück in die Prüfung.
                var back = cur.Status == Statuses.Approved;
                reopened = back;
                tx.Audit(user, "Eintrag geändert", $"Eintrag #{id}, Revision {cur.Rev + 1}" + (back ? $", Freigabe aufgehoben: {Statuses.Approved} → {Statuses.Review}" : "")
                    + (confirms ? ", Vorschlag des Autopiloten damit bestätigt" : ""));
                return Results.Ok(new { rev = cur.Rev + 1, status = back ? Statuses.Review : cur.Status });
            });
            if (reopened) ReviewAgain(notifier, d, cfg, ctx, u, [id]);
            return result;
        }).RequireAuthorization(Roles.Author);

        app.MapDelete("/api/entries/{id:long}", (long id, ClaimsPrincipal u, Db d) =>
        {
            var user = u.Login();
            return d.Write(tx =>
            {
                var cur = Get(d, id);
                if (cur is null) return Results.NotFound();
                if (cur.LockedFor(user, AppClock.UtcNow)) return Http.Fail(423, $"{cur.LockedBy} bearbeitet diesen Eintrag gerade.");
                Snapshot(tx, id, user, deleted: true);
                var files = tx.Exec("DELETE FROM entry_files WHERE entry_id=$a", id);
                tx.Exec("DELETE FROM entries WHERE id=$a", id);
                Author(tx, cur.ReleaseId, id, user);
                Reopen(tx, cur.ReleaseId, user);
                tx.Audit(user, "Eintrag entfernt", $"Eintrag #{id} {cur.Title}" + (files > 0 ? $", mit {files} Dokument(en) als Testnachweis" : ""));
                return Results.Ok();
            });
        }).RequireAuthorization(Roles.Author);

        // Board: Eintrag in eine andere Spalte schieben.
        app.MapPost("/api/entries/{id:long}/move", (long id, MoveIn input, ClaimsPrincipal u, Db d, Notifier notifier, IConfiguration cfg, HttpContext ctx) =>
        {
            var user = u.Login();
            var target = input.Status ?? "";
            if (!Statuses.All.Contains(target)) return Results.BadRequest("Unbekannter Status");
            var moved = false;
            var result = d.Write(tx =>
            {
                var cur = Get(d, id);
                if (cur is null) return Results.NotFound();
                if (cur.Status == target) return Results.Ok();
                // Nur den Stand verschieben, den man gesehen hat. Sonst gäbe ein Prüfer eine Fassung frei, die er nie gelesen hat.
                // Freigeben verlangt die gelesene Revision, auch von Skripten und fremden Clients.
                if (target == Statuses.Approved && input.Rev is null) return Results.BadRequest("Zum Freigeben gehört die Revision (rev), die geprüft wurde.");
                if (input.Rev is { } seen && seen != cur.Rev)
                    return Results.Json(new { message = "Jemand hat den Eintrag inzwischen geändert. Bitte neu laden und nochmals prüfen.", current = Dto(cur) }, statusCode: 409);
                if (target == Statuses.Approved && cur.LockedFor(user, AppClock.UtcNow)) return Http.Fail(423, $"{cur.LockedBy} bearbeitet diesen Eintrag gerade.");
                var reviewer = u.IsInRole(Roles.Reviewer) || u.IsInRole(Roles.Approver);
                if (target == Statuses.Approved)
                {
                    if (!reviewer) return Http.Fail(403, "Freigeben dürfen Prüfer und Freigeber.");
                    if (cur.Status != Statuses.Review) return Http.Fail(409, "Ein Eintrag wird zuerst geprüft.");
                    if (cur.Unconfirmed) return Http.Fail(409, "Diesen Vorschlag des Autopiloten muss zuerst eine Person bestätigen.");
                    if (Completeness.Gaps(cur) is { Length: > 0 } g) return Http.Fail(409, "Es fehlt noch: " + string.Join(", ", g));
                    if (tx.Scalar("SELECT 1 FROM authors WHERE entry_id=$a AND user=$b", id, user) is not null)
                    {
                        if ((input.Reason?.Length ?? 0) > Limits.Text) return Results.BadRequest("Die Begründung ist zu lang.");
                        var (error, ex) = AuthorRule.Check(AuthorRule.Current(d), input.Reason, "diesem Eintrag");
                        if (error is not null) return Http.Fail(403, error);
                        tx.Audit(user, "Vier-Augen-Ausnahme", $"Eintrag #{id}: {ex}");
                    }
                }
                else if (!u.IsInRole(Roles.Author) && !reviewer) return Http.Fail(403, "Dafür braucht es die Rolle Autor oder Prüfer.");
                tx.Exec("UPDATE entries SET status=$a, rev=rev+1 WHERE id=$b", target, id);
                Snapshot(tx, id, user);
                if (target != Statuses.Approved) Reopen(tx, cur.ReleaseId, user);
                tx.Audit(user, "Eintrag verschoben", $"Eintrag #{id}: {cur.Status} → {target}");
                moved = true;
                return Results.Ok();
            });
            // Prüfer benachrichtigen (E-Mail, Teams), wenn eingeschaltet. Läuft im Hintergrund, nach dem Speichern.
            if (moved && target == Statuses.Review) notifier.ReviewWaiting(d, id, user, u.Display(), DistributionApi.BaseUrl(d, cfg, ctx));
            return result;
        });

        // Wer bearbeitet, sperrt den Eintrag für zwei Minuten. Die Oberfläche verlängert die Sperre, solange sie offen ist.
        app.MapPost("/api/entries/{id:long}/lock", (long id, ClaimsPrincipal u, Db d) =>
        {
            var user = u.Login();
            return d.Write(tx =>
            {
                var cur = Get(d, id);
                if (cur is null) return Results.NotFound();
                if (cur.LockedFor(user, AppClock.UtcNow)) return Http.Fail(423, $"{cur.LockedBy} bearbeitet diesen Eintrag gerade.");
                tx.Exec("UPDATE entries SET locked_by=$a, locked_until=$b WHERE id=$c", user, AppClock.UtcNow.AddMinutes(2).ToString("o"), id);
                return Results.Ok();
            });
        }).RequireAuthorization(Roles.Author);

        app.MapPost("/api/entries/{id:long}/unlock", (long id, ClaimsPrincipal u, Db d) =>
        {
            d.Write(tx => tx.Exec("UPDATE entries SET locked_by='', locked_until='' WHERE id=$a AND locked_by=$b", id, u.Login()));
            return Results.Ok();
        });

        app.MapGet("/api/entries/{id:long}", (long id, Db d) => Get(d, id) is { } e ? Results.Ok(Dto(e)) : Results.NotFound());

        app.MapGet("/api/entries/{id:long}/comments", (long id, Db d) => d.Query(
            "SELECT c.id, c.user, COALESCE(u.display, c.user), c.ts, c.text FROM comments c LEFT JOIN users u ON u.login=c.user WHERE c.entry_id=$a ORDER BY c.id",
            r => new { id = r.GetInt64(0), user = r.GetString(1), display = r.GetString(2), ts = r.GetString(3), text = r.GetString(4) }, id));

        app.MapPost("/api/entries/{id:long}/comments", (long id, CommentIn input, ClaimsPrincipal u, Db d) =>
        {
            var text = input.Text?.Trim() ?? "";
            if (text.Length == 0) return Results.BadRequest("Kommentar ist leer");
            if (text.Length > Limits.Text) return Results.BadRequest($"Kommentar ist länger als {Limits.Text} Zeichen");
            var user = u.Login();
            var cid = d.Write(tx =>
            {
                if (tx.Scalar("SELECT 1 FROM entries WHERE id=$a", id) is null) return (long?)null;
                var cid = tx.Insert("INSERT INTO comments(entry_id, user, ts, text) VALUES($a,$b,$c,$d)", id, user, AppClock.UtcNow.ToString("o"), text);
                tx.Audit(user, "Kommentar", $"Eintrag #{id}, Kommentar #{cid}");
                return cid;
            });
            return cid is null ? Results.NotFound() : Results.Ok(new { id = cid });
        });
    }
}
