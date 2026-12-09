using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

/// <summary>
/// Start-Seite «Mein Tag»: was die angemeldete Person jetzt tun kann, über alle offenen Releases.
/// Nur Lesen; die Aufgaben werden aus den Daten abgeleitet, nicht gespeichert.
/// </summary>
public static class MyDayApi
{
    /// <summary>Eine Aufgabe. Kind: ergaenzen, einreichen, pruefen, go, verteilen, nachbetrachtung, veroeffentlichen.</summary>
    public sealed record Task(string Kind, long ReleaseId, string Release, long? EntryId, string Title, string What, string Href);

    public const int Max = 50;

    public static List<Task> For(Db db, ClaimsPrincipal u, DateOnly today)
    {
        var login = u.Login();
        var display = u.Display();
        bool Is(string role) => u.IsInRole(role);
        var author = Is(Roles.Author);
        var reviewer = Is(Roles.Reviewer) || Is(Roles.Approver);
        var simple = Workflow.IsSimple(db);
        var strict = AuthorRule.Current(db) == AuthorRule.Strict;
        bool Mine(Entry e, HashSet<long> written) => written.Contains(e.Id)
            || (e.Owner.Length > 0 && (e.Owner.Equals(display, StringComparison.OrdinalIgnoreCase) || e.Owner.Equals(login, StringComparison.OrdinalIgnoreCase)));

        var written = db.Query("SELECT entry_id FROM authors WHERE user=$a", r => r.GetInt64(0), login).ToHashSet();
        var releases = db.Query("SELECT id, name, status, planned, review_result FROM releases WHERE archived_at='' ORDER BY planned, id",
            r => (Id: r.GetInt64(0), Name: r.GetString(1), Status: r.GetString(2), Planned: r.GetString(3), Review: r.GetString(4)));
        var list = new List<Task>();
        foreach (var r in releases)
        {
            var entries = ReleaseApi.Entries(db, r.Id);
            var approved = r.Status == Statuses.Approved;
            string T(Entry e) => e.Title.Length > 0 ? e.Title : "(ohne Titel)";
            string Open(Entry e) => "#/eintrag/" + e.Id;

            if (simple)
            {
                if (approved || !author) continue;
                foreach (var e in entries.Where(e => Workflow.Gaps(e).Length > 0))
                    list.Add(new("ergaenzen", r.Id, r.Name, e.Id, T(e), "Fehlt: " + string.Join(", ", Workflow.Gaps(e)), Open(e)));
                if (entries.Count > 0 && entries.All(e => Workflow.Gaps(e).Length == 0))
                    list.Add(new("veroeffentlichen", r.Id, r.Name, null, r.Name, "Alle Einträge sind erfasst. Bereit für das PDF.", "#/release/" + r.Id));
                continue;
            }

            if (!approved)
            {
                // Vorschläge des Autopiloten: ein Stapel pro Release, zum Bestätigen mit einem Klick pro Eintrag.
                var unconfirmed = entries.Count(e => e.Unconfirmed);
                if (unconfirmed > 0 && author)
                    list.Add(new("bestaetigen", r.Id, r.Name, null, r.Name,
                        unconfirmed == 1 ? "1 Vorschlag des Autopiloten wartet auf Ihre Bestätigung." : $"{unconfirmed} Vorschläge des Autopiloten warten auf Ihre Bestätigung.", "#/bestaetigen/" + r.Id));
                foreach (var e in entries.Where(e => !e.Unconfirmed))
                {
                    var gaps = Completeness.Gaps(e);
                    if (e.Status == Statuses.Draft && author && Mine(e, written))
                        list.Add(gaps.Length > 0
                            ? new("ergaenzen", r.Id, r.Name, e.Id, T(e), "Fehlt: " + string.Join(", ", gaps), Open(e))
                            : new("einreichen", r.Id, r.Name, e.Id, T(e), "Vollständig. Zur Prüfung geben.", Open(e)));
                    else if (e.Status == Statuses.Review && reviewer && gaps.Length == 0 && !(strict && written.Contains(e.Id)))
                        list.Add(new("pruefen", r.Id, r.Name, e.Id, T(e), "Wartet auf eine zweite Person.", Open(e)));
                }
                var releaseAuthor = written.Count > 0 && entries.Any(e => written.Contains(e.Id));
                if (Is(Roles.Approver) && entries.Count > 0 && entries.All(e => e.Status == Statuses.Approved) && !(strict && releaseAuthor))
                    list.Add(new("go", r.Id, r.Name, null, r.Name, "Alle Einträge sind geprüft. Gates ansehen und Go erteilen.", "#/release/" + r.Id));
                continue;
            }

            var sent = db.Query("SELECT COUNT(*) FROM recipients WHERE release_id=$a AND seal_id=$b AND sent_at<>''", x => x.GetInt64(0), r.Id, DistributionApi.CurrentSeal(db, r.Id)).Single();
            if (sent == 0 && (author || reviewer || Is(Roles.Admin)))
                list.Add(new("verteilen", r.Id, r.Name, null, r.Name, "Go ist erteilt. Jetzt an die Empfänger schicken.", "#/verteilen/" + r.Id));
            var live = LiveApi.StateOf(db, r.Id).Live;
            var liveDone = live is LiveApi.Done or LiveApi.RolledBack || Lifecycle.LiveDone(r.Planned, today);
            if (liveDone && author && db.Query("SELECT COUNT(*) FROM release_checks WHERE release_id=$a", x => x.GetInt64(0), r.Id).Single() == 0
                && r.Planned.CompareTo(today.AddDays(-30).ToString("yyyy-MM-dd")) >= 0)
                list.Add(new("sollist", r.Id, r.Name, null, r.Name, "Inventar nach dem Go-Live einlesen und mit dem Release vergleichen.", "#/sollist/" + r.Id));
            if (liveDone && r.Review.Length == 0 && (author || Is(Roles.Approver)))
                list.Add(new("nachbetrachtung", r.Id, r.Name, null, r.Name, "Drei kurze Fragen, danach lässt es sich archivieren.", "#/release/" + r.Id));
        }
        return list.Take(Max).ToList();
    }

    public static void Map(WebApplication app) =>
        app.MapGet("/api/me/tasks", (ClaimsPrincipal u, Db db) => Results.Ok(For(db, u, DateOnly.FromDateTime(DateTime.Now))));
}
