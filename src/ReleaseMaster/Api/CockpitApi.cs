using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record ReasonIn(string? Reason);

/// <summary>Cockpit eines Release: Gates, Bereitschaft, Ablauf, nächste Schritte, Go und No-Go.</summary>
public static class CockpitApi
{
    /// <summary>Freeze-Fenster. Mit Kunde nur die allgemeinen und die dieses Kunden (Kundenkartei); ohne Kunde alle.</summary>
    public static List<(string Start, string End, string Name)> Freezes(Db db, string? customer = null) => customer is null
        ? db.Query("SELECT start_date, end_date, name || CASE WHEN customer<>'' THEN ' (' || customer || ')' ELSE '' END FROM freeze_windows ORDER BY start_date",
            r => (r.GetString(0), r.GetString(1), r.GetString(2)))
        : db.Query("SELECT start_date, end_date, name FROM freeze_windows WHERE customer='' OR lower(customer)=lower($a) ORDER BY start_date",
            r => (r.GetString(0), r.GetString(1), r.GetString(2)), customer.Trim());

    /// <summary>Wer mehrere Releases nacheinander auswertet, lädt den Stand des Ticket-Systems einmal und gibt ihn mit.</summary>
    public static Gate[] GatesFor(Db db, ReleaseRow r, List<Entry> entries, HeatState? heat = null) =>
        Gates.Evaluate(r, entries, Freezes(db, r.Customer), heat ?? HeatState.Load(db));

    private sealed record Todo(string Who, string What, long? EntryId);

    private static List<Todo> Todos(List<Entry> entries)
    {
        var list = new List<Todo>();
        foreach (var e in entries)
        {
            var title = "«" + (e.Title.Length > 0 ? e.Title : "ohne Titel") + "»";
            var who = e.Owner.Length > 0 ? e.Owner : "Ohne Verantwortliche Person";
            if (Completeness.Gaps(e) is { Length: > 0 } g) list.Add(new(who, $"{title}: {string.Join(", ", g)} ergänzen", e.Id));
            else if (e.Risk == "Hoch" && e.Rollback != "Getestet") list.Add(new(who, $"{title}: Rollback testen", e.Id));
            if (string.IsNullOrWhiteSpace(e.TextBusiness) || (Gates.InManagementView(e) && string.IsNullOrWhiteSpace(e.TextMgmt)))
                list.Add(new(who, $"{title}: Texte für Fachbereich und Management schreiben", e.Id));
            if (e.Status == Statuses.Review && Completeness.Gaps(e).Length == 0) list.Add(new("Prüfer", $"{title} prüfen und freigeben", e.Id));
            if (e.Status == Statuses.Draft && Completeness.Gaps(e).Length == 0) list.Add(new(who, $"{title} zur Prüfung geben", e.Id));
        }
        return list.Take(8).ToList();
    }

    private static object Systems(List<Entry> entries) => entries
        .SelectMany(e => e.Impact.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => (System: s, e.Risk)))
        .GroupBy(x => x.System, StringComparer.OrdinalIgnoreCase)
        .Select(g => new { name = g.First().System, risk = Risk.Max(g.Select(x => x.Risk)), entries = g.Count() })
        .OrderByDescending(x => Array.IndexOf(Risk.Levels, x.risk)).ThenByDescending(x => x.entries).Take(8).ToList();

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/releases/{id:long}/cockpit", (long id, Db db, IConfiguration cfg, ClaimsPrincipal u) =>
        {
            var r = ReleaseApi.Get(db, id);
            if (r is null) return Results.NotFound();
            var entries = ReleaseApi.Entries(db, id);
            var gates = GatesFor(db, r, entries);
            var (nogo, archived) = db.Query("SELECT nogo_reason, archived_at FROM releases WHERE id=$a", x => (x.GetString(0), x.GetString(1)), id).Single();
            // Nur Verteilungen der aktuell gültigen Fassung zählen; nach dem Wiederöffnen gilt keine.
            var (sent, acked) = r.Status != Statuses.Approved ? (0, 0) : db.Query(
                "SELECT COALESCE(SUM(CASE WHEN sent_at<>'' THEN 1 ELSE 0 END), 0), COALESCE(SUM(CASE WHEN ack_at<>'' THEN 1 ELSE 0 END), 0) FROM recipients WHERE release_id=$a AND seal_id=$b",
                x => (x.GetInt32(0), x.GetInt32(1)), id, DistributionApi.CurrentSeal(db, id)).Single();
            var live = LiveApi.StateOf(db, id);
            var stage = Lifecycle.Stage(entries.Count,
                entries.All(e => e.Status != Statuses.Draft), entries.All(e => e.Status == Statuses.Approved),
                r.Status == Statuses.Approved, live.Live is LiveApi.Done or LiveApi.RolledBack || Lifecycle.LiveDone(r.Planned, AppClock.Today), archived.Length > 0);
            var simple = Workflow.IsSimple(db);
            if (simple) stage = r.Status == Statuses.Approved ? Workflow.Published : Workflow.Draft;
            return Results.Ok(new
            {
                release = r, nogo, archived, hasSeal = db.Query("SELECT COUNT(*) FROM seals WHERE release_id=$a", x => x.GetInt64(0), id).Single() > 0, deleteRequest = ArchiveDeleteApi.Pending(db, id), stage, stages = simple ? Workflow.Stages : Lifecycle.Stages, simple,
                publishGaps = entries.Where(e => Workflow.Gaps(e).Length > 0)
                    .Select(e => new { id = e.Id, title = e.Title, missing = Workflow.Gaps(e) }),
                gates, readiness = Gates.Readiness(gates),
                todos = Todos(entries), systems = Systems(entries),
                risk = Risk.Max(entries.Select(e => e.Risk)), entries = entries.Count, sent, acked,
                review = GoLiveApi.ReviewOf(db, id), lessons = GoLiveApi.Lessons(db, id), live,
                pilot = PilotApi.Cockpit(db, cfg, r, entries, gates, u),
            });
        });

        app.MapPost("/api/releases/{id:long}/nogo", (long id, ReasonIn input, ClaimsPrincipal u, Db db) =>
        {
            var reason = input.Reason?.Trim() ?? "";
            if (reason.Length == 0) return Results.BadRequest("Bitte eine Begründung angeben.");
            if (reason.Length > Limits.Text) return Results.BadRequest($"Begründung ist länger als {Limits.Text} Zeichen");
            return db.Write(tx =>
            {
                if (tx.Exec("UPDATE releases SET nogo_reason=$a WHERE id=$b", reason, id) == 0) return Results.NotFound();
                tx.Audit(u.Login(), "No-Go", $"Release #{id}: {reason}");
                return Results.Ok();
            });
        }).RequireAuthorization(Roles.Approver);

        app.MapPost("/api/releases/{id:long}/archive", (long id, ClaimsPrincipal u, Db db) => db.Write(tx =>
        {
            var r = ReleaseApi.Get(db, id);
            if (r is null) return Results.NotFound();
            if (r.Status != Statuses.Approved) return Http.Fail(409, "Archivieren geht erst nach dem Go.");
            if ((string)tx.Scalar("SELECT review_result FROM releases WHERE id=$a", id)! is { Length: 0 })
                return Http.Fail(409, "Archivieren geht erst nach der Nachbetrachtung: drei kurze Fragen im Cockpit.");
            // Ein laufender Go-Live muss zuerst enden: Im Archiv wären Schritte und Rollback gesperrt.
            if ((string)tx.Scalar("SELECT live_state FROM releases WHERE id=$a", id)! == LiveApi.Running)
                return Http.Fail(409, "Der Go-Live läuft noch. Archivieren geht, sobald er abgeschlossen oder zurückgerollt ist.");
            tx.Exec("UPDATE releases SET archived_at=$a WHERE id=$b", AppClock.UtcNow.ToString("o"), id);
            tx.Audit(u.Login(), "Release archiviert", $"Release #{id}");
            return Results.Ok();
        })).RequireAuthorization(Roles.Approver);
    }
}
