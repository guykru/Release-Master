using System.Net.Mail;
using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record GoLiveIn(string? WindowFrom, string? WindowTo, int[]? Announce);
public sealed record ReviewIn(string? Result, string? Issues, string? Lesson);
public sealed record VersionItemIn(long AppId, string? Version);
public sealed record VersionsIn(VersionItemIn[]? Items);

/// <summary>Rund um den Go-Live: Wartungsfenster, automatische Vorankündigung und Nachbetrachtung.</summary>
public static class GoLiveApi
{
    public static readonly string[] Results3 = ["Erfolgreich", "Mit Problemen", "Zurückgerollt"];

    public sealed record Review(string Result, string Issues, string Lesson, string By, string At);
    public sealed record Lesson(long ReleaseId, string Release, string Text, string By, string At, string Apps);

    public static (string From, string To, string Announce) Window(Db db, long id) =>
        db.Query("SELECT window_from, window_to, announce FROM releases WHERE id=$a", r => (r.GetString(0), r.GetString(1), r.GetString(2)), id).Single();

    public static Review ReviewOf(Db db, long id) =>
        db.Query("SELECT review_result, review_issues, review_lesson, review_by, review_at FROM releases WHERE id=$a",
            r => new Review(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)), id).Single();

    /// <summary>Lehren aus früheren Releases, die eine Applikation mit diesem Release teilen. Die jüngsten zuerst.</summary>
    public static List<Lesson> Lessons(Db db, long id) => db.Query("""
        SELECT r.id, r.name, r.review_lesson, r.review_by, r.review_at,
               (SELECT string_agg(a.name, ', ') FROM release_apps x JOIN applications a ON a.id = x.app_id
                 WHERE x.release_id = r.id AND x.app_id IN (SELECT app_id FROM release_apps WHERE release_id = $a))
        FROM releases r
        WHERE r.id <> $a AND r.review_lesson <> ''
          AND EXISTS (SELECT 1 FROM release_apps x WHERE x.release_id = r.id AND x.app_id IN (SELECT app_id FROM release_apps WHERE release_id = $a))
        ORDER BY r.review_at DESC LIMIT 3
        """, r => new Lesson(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.IsDBNull(5) ? "" : r.GetString(5)), id);

    public static List<SentAnnouncement> Sent(Db db, long id) =>
        db.Query("SELECT kind, planned, lead, ts, sent FROM announcements WHERE release_id=$a ORDER BY id",
            r => new SentAnnouncement(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.GetInt32(4)), id);

    private static bool Time(string s) => s.Length == 0 || TimeOnly.TryParseExact(s, "HH:mm", out _);

    private sealed record Person(string Name, string Email, string Audience);

    /// <summary>
    /// Verschickt fällige Vorankündigungen. Ohne Mailserver geschieht nichts: die Oberfläche zeigt dann die Texte zum Kopieren.
    /// Gibt die Zahl der verschickten Mails zurück.
    /// </summary>
    public static int SendDue(Db db, Mailer mailer, DateOnly today, ILogger? log = null)
    {
        if (!mailer.Configured) return 0;
        var total = 0;
        var candidates = db.Query("SELECT id, announce FROM releases WHERE archived_at='' AND planned<>''", r => (r.GetInt64(0), r.GetString(1)));
        foreach (var (id, announce) in candidates)
        {
            var r = ReleaseApi.Get(db, id)!;
            var sent = Sent(db, id);
            if (announce.Length == 0 && sent.Count == 0) continue;
            var due = Announce.Due(today, r.Planned, Announce.ParseDays(announce), sent);
            if (due is null) continue;
            var people = db.Query("SELECT name, email, audience FROM recipients WHERE release_id=$a", x => new Person(x.GetString(0), x.GetString(1), x.GetString(2)), id);
            if (people.Count == 0) continue;
            var (from, to, _) = Window(db, id);
            var entries = ReleaseApi.Entries(db, id);
            // Vorschläge des Autopiloten, die noch keine Person bestätigt hat, gehen nicht an Kunden. Sobald alle bestätigt
            // sind, holt der nächste Lauf die Ankündigung nach.
            if (entries.Any(e => e.Unconfirmed)) { log?.LogInformation("Vorankündigung für Release {Id} wartet: Vorschläge des Autopiloten sind noch nicht bestätigt", id); continue; }
            var ok = 0;
            foreach (var p in people)
            {
                var m = Announce.Text(due.Value.Kind, r, from, to, p.Audience, p.Name, entries, due.Value.Lead);
                try { mailer.Send(p.Email, m.Subject, m.Body); ok++; }
                catch (Exception e) when (e is SmtpException or FormatException or InvalidOperationException or IOException)
                {
                    log?.LogError("Vorankündigung an {Email} fehlgeschlagen: {Message}", p.Email, e.Message);
                }
            }
            // Ganz gescheitert: beim nächsten Durchlauf neu versuchen. Teilweise: festhalten, damit niemand doppelt Post bekommt.
            if (ok == 0) continue;
            db.Write(tx =>
            {
                tx.Exec("INSERT INTO announcements(release_id, kind, planned, lead, ts, sent) VALUES($a,$b,$c,$d,$e,$f)",
                    id, due.Value.Kind, r.Planned, due.Value.Lead, DateTime.UtcNow.ToString("o"), ok);
                tx.Audit("System (Vorankündigung)", due.Value.Kind == Announce.Correction ? "Terminänderung angekündigt" : "Vorankündigung verschickt",
                    $"Release #{id}, {due.Value.Kind}, Termin {r.Planned}, {ok} von {people.Count} Empfängern");
                return 0;
            });
            total += ok;
        }
        return total;
    }

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/releases/{id:long}/golive", (long id, Db db, Mailer mailer) =>
        {
            var r = ReleaseApi.Get(db, id);
            if (r is null) return Results.NotFound();
            var (from, to, announce) = Window(db, id);
            var entries = ReleaseApi.Entries(db, id);
            var days = Announce.ParseDays(announce);
            var sent = Sent(db, id);
            var recipients = db.Query("SELECT audience, COUNT(*) FROM recipients WHERE release_id=$a GROUP BY audience", x => (x.GetString(0), x.GetInt32(1)), id)
                .ToDictionary(x => x.Item1, x => x.Item2);
            var due = Announce.Due(DateOnly.FromDateTime(DateTime.Now), r.Planned, days, sent);
            var kind = due?.Kind ?? (days.Length > 0 ? "T-" + days.Min() : "T-7");
            var preview = DistributionApi.Audiences.Keys.ToDictionary(a => a, a => Announce.Text(kind, r, from, to, a, "[Name]", entries, due?.Lead));
            return Results.Ok(new
            {
                windowFrom = from, windowTo = to, announce = days, choices = Announce.Choices, mail = mailer.Configured,
                when = Announce.When(r.Planned, from, to), unavailable = Announce.Unavailable(entries),
                recipients, sent, preview, waiting = entries.Count(e => e.Unconfirmed),
            });
        }).RequireAuthorization(AuthSetup.WorkPolicy);

        app.MapPut("/api/releases/{id:long}/golive", (long id, GoLiveIn input, ClaimsPrincipal u, Db db) =>
        {
            var from = input.WindowFrom?.Trim() ?? "";
            var to = input.WindowTo?.Trim() ?? "";
            if (!Time(from) || !Time(to)) return Results.BadRequest("Zeit im Format HH:MM angeben, z. B. 06:00");
            var announce = Announce.JoinDays(input.Announce ?? []);
            return db.Write(tx =>
            {
                var old = tx.Read("SELECT window_from, window_to, announce FROM releases WHERE id=$a", x => (x.GetString(0), x.GetString(1), x.GetString(2)), id).FirstOrDefault();
                if (old == default) return Results.NotFound();
                if (old == (from, to, announce)) return Results.Ok();
                tx.Exec("UPDATE releases SET window_from=$a, window_to=$b, announce=$c WHERE id=$d", from, to, announce, id);
                tx.Audit(u.Login(), "Go-Live geplant", $"Release #{id}: Fenster {(from.Length > 0 ? from : "offen")} bis {(to.Length > 0 ? to : "offen")}, " +
                    $"Vorankündigung {(announce.Length > 0 ? string.Join(" und ", announce.Split(',').Select(d => d + " Tag(e) vorher")) : "aus")}");
                return Results.Ok();
            });
        }).RequireAuthorization(Roles.Author);

        app.MapPut("/api/releases/{id:long}/review", (long id, ReviewIn input, ClaimsPrincipal u, Db db, IConfiguration cfg) =>
        {
            if (!u.IsInRole(Roles.Author) && !u.IsInRole(Roles.Approver)) return Results.Forbid();
            var result = input.Result ?? "";
            var issues = input.Issues?.Trim() ?? "";
            var lesson = input.Lesson?.Trim() ?? "";
            if (!Results3.Contains(result)) return Results.BadRequest("Ergebnis muss Erfolgreich, Mit Problemen oder Zurückgerollt sein");
            if (issues.Length > Limits.Text || lesson.Length > Limits.Text) return Results.BadRequest($"Text ist länger als {Limits.Text} Zeichen");
            if (result != Results3[0] && issues.Length == 0) return Results.BadRequest("Bitte kurz beschreiben, was nicht wie geplant lief.");
            var auto = AdminApi.Setting(db, cfg, VersionTakeover.AutoSetting) == "an";
            return db.Write(tx =>
            {
                var r = ReleaseApi.Get(db, id);
                if (r is null) return Results.NotFound();
                if (r.Status != Statuses.Approved) return Http.Fail(409, "Die Nachbetrachtung gibt es erst nach dem Go.");
                if ((string)tx.Scalar("SELECT archived_at FROM releases WHERE id=$a", id)! is { Length: > 0 }) return Http.Fail(409, "Das Release ist archiviert.");
                // Wurden die Versionen schon übernommen, darf «Zurückgerollt» sie nicht stehen lassen: zurücksetzen, soweit der
                // Versionsverlauf den Stand davor kennt; sonst zuerst in der Applikationsliste korrigieren.
                if (!VersionTakeover.ResultAllows(result))
                {
                    VersionTakeover.Reset(tx, id, r.Name, "zurückgerollt (Nachbetrachtung)", u.Login());
                    var still = VersionTakeover.StillFromRelease(tx, id);
                    if (still.Count > 0)
                        return tx.Abort(Http.Fail(409, "Die Versionen dieses Release sind schon in der Applikationsliste übernommen. Bitte dort zuerst die Version zurücksetzen: " +
                            string.Join(", ", still) + "."));
                }
                tx.Exec("UPDATE releases SET review_result=$a, review_issues=$b, review_lesson=$c, review_by=$d, review_at=$e WHERE id=$f",
                    result, issues, lesson, u.Login(), DateTime.UtcNow.ToString("o"), id);
                tx.Audit(u.Login(), "Nachbetrachtung", $"Release #{id}: {result}" + (lesson.Length > 0 ? ", Lehre festgehalten" : ""));
                // Auf Wunsch (Einstellung) die bekannten neuen Versionen gleich in die Applikationsliste übernehmen.
                // Beim Verknüpfen festgehaltene Versionen immer, eingeplante Zielversionen nur mit der Einstellung «automatisch».
                if (VersionTakeover.ResultAllows(result) && !VersionTakeover.LiveRolledBack(tx, id) && (string)tx.Scalar("SELECT versions_at FROM releases WHERE id=$a", id)! is { Length: 0 })
                    VersionTakeover.AfterReview(tx, id, r.Name, u.Login(), auto);
                return Results.Ok();
            });
        });

        // Versionen nach dem Release in die Applikationsliste übernehmen («Zuletzt aktualisiert in»).
        app.MapGet("/api/releases/{id:long}/versions", (long id, Db db, IConfiguration cfg) =>
        {
            var r = ReleaseApi.Get(db, id);
            if (r is null) return Results.NotFound();
            var (result, at, by) = db.Query("SELECT review_result, versions_at, versions_by FROM releases WHERE id=$a",
                x => (x.GetString(0), x.GetString(1), x.GetString(2)), id).Single();
            var rows = db.Write(tx => VersionTakeover.Proposals(tx, id));
            return Results.Ok(new
            {
                ready = r.Status == Statuses.Approved && VersionTakeover.ResultAllows(result) && !db.Write(tx => VersionTakeover.LiveRolledBack(tx, id)), result, doneAt = at, doneBy = by,
                auto = AdminApi.Setting(db, cfg, VersionTakeover.AutoSetting) == "an",
                rows = rows.Select(p => new { p.AppId, p.Name, p.Customer, from = p.From, to = p.To, p.Known, p.Current, @explicit = p.Explicit }),
            });
        }).RequireAuthorization(AuthSetup.WorkPolicy);

        app.MapPost("/api/releases/{id:long}/versions", (long id, VersionsIn input, ClaimsPrincipal u, Db db) =>
        {
            if (!u.IsInRole(Roles.Author) && !u.IsInRole(Roles.Approver)) return Results.Forbid();
            var items = (input.Items ?? []).Select(i => (i.AppId, i.Version ?? "")).ToList();
            return db.Write(tx =>
            {
                var r = ReleaseApi.Get(db, id);
                if (r is null) return Results.NotFound();
                if (r.Status != Statuses.Approved) return Http.Fail(409, "Versionen lassen sich erst nach dem Go übernehmen.");
                var (result, at) = tx.Read("SELECT review_result, versions_at FROM releases WHERE id=$a", x => (x.GetString(0), x.GetString(1)), id).Single();
                if (!VersionTakeover.ResultAllows(result))
                    return Http.Fail(409, result.Length == 0 ? "Bitte zuerst die Nachbetrachtung ausfüllen." : "Das Release wurde zurückgerollt; die Versionen bleiben unverändert.");
                if (VersionTakeover.LiveRolledBack(tx, id)) return Http.Fail(409, "Das Release wurde zurückgerollt; die Versionen bleiben unverändert.");
                if (at.Length > 0) return Http.Fail(409, "Die Versionen dieses Release wurden schon übernommen.");
                var (changed, error) = VersionTakeover.Apply(tx, id, r.Name, items, u.Login(), auto: false);
                if (error is not null) return tx.Abort(Results.BadRequest(error));
                return Results.Ok(new { changed = changed.Count });
            });
        });
    }
}

/// <summary>Prüft alle paar Minuten, ob eine Vorankündigung fällig ist.</summary>
public sealed class AnnounceScheduler(Db db, Mailer mailer, ILogger<AnnounceScheduler> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        do
        {
            try { GoLiveApi.SendDue(db, mailer, DateOnly.FromDateTime(DateTime.Now), log); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "Vorankündigung fehlgeschlagen"); }
        } while (await timer.WaitForNextTickAsync(stop));
    }
}
