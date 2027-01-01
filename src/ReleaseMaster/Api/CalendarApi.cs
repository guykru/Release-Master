using System.Globalization;
using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record FreezeIn(string? Name, string? Start, string? End, string? Customer = null);
public sealed record EventIn(string? Date, string? Title);
public sealed record PlannedIn(string? Planned);

/// <summary>Change-Kalender: Releases, Freeze-Fenster, eigene Termine und Konfliktprüfung.</summary>
public static class CalendarApi
{
    private static bool Day(string? s, out DateOnly d) => DateOnly.TryParseExact(s ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d);

    public static string[] MaintenanceDays(Db db, IConfiguration cfg) =>
        AdminApi.Setting(db, cfg, "Calendar:MaintenanceDays").Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(Conflicts.Weekdays.Contains).ToArray();

    private static List<(long Id, string Name, string Customer, string Planned)> Releases(Db db) =>
        db.Query("SELECT id, name, customer, planned FROM releases WHERE planned<>''", r => (r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3)));

    private static List<(string Date, string Title)> Events(Db db) =>
        db.Query("SELECT date, title FROM calendar_events", r => (r.GetString(0), r.GetString(1)));

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/calendar", (string? month, Db db, IConfiguration cfg) =>
        {
            if (!DateOnly.TryParseExact((month ?? "") + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var first))
                return Results.BadRequest("Monat im Format JJJJ-MM angeben");
            var freezes = CockpitApi.Freezes(db);
            var releases = db.Query("SELECT id, name, customer, planned, status FROM releases WHERE planned LIKE $a",
                r => (Id: r.GetInt64(0), Name: r.GetString(1), Customer: r.GetString(2), Planned: r.GetString(3), Status: r.GetString(4)), month + "-%");
            var events = db.Query("SELECT id, date, title FROM calendar_events WHERE date LIKE $a", r => (Id: r.GetInt64(0), Date: r.GetString(1), Title: r.GetString(2)), month + "-%");
            var maint = MaintenanceDays(db, cfg);
            var days = Enumerable.Range(0, DateTime.DaysInMonth(first.Year, first.Month)).Select(i =>
            {
                var d = first.AddDays(i);
                var iso = d.ToString("yyyy-MM-dd");
                var fz = freezes.FirstOrDefault(f => string.CompareOrdinal(f.Start, iso) <= 0 && string.CompareOrdinal(iso, f.End) <= 0);
                return new
                {
                    date = iso, weekday = Conflicts.Short(d), freeze = fz.Name ?? "", maintenance = maint.Contains(Conflicts.Short(d)),
                    events = releases.Where(r => r.Planned == iso).Select(r => new { kind = "Release", title = r.Name, id = r.Id, customer = r.Customer, status = r.Status })
                        .Concat(events.Where(e => e.Date == iso).Select(e => new { kind = "Termin", title = e.Title, id = e.Id, customer = "", status = "" })).ToList(),
                };
            }).ToList();
            return Results.Ok(new { month, maintenanceDays = maint, days });
        });

        app.MapGet("/api/freezes", (Db db) => db.Query("SELECT id, name, start_date, end_date, customer FROM freeze_windows ORDER BY start_date",
            r => new { id = r.GetInt64(0), name = r.GetString(1), start = r.GetString(2), end = r.GetString(3), customer = r.GetString(4) }));

        app.MapPost("/api/freezes", (FreezeIn f, ClaimsPrincipal u, Db db) =>
        {
            var name = f.Name?.Trim() ?? "";
            if (name.Length == 0 || name.Length > Limits.Name) return Results.BadRequest("Name fehlt oder ist zu lang");
            if (!Day(f.Start, out var s) || !Day(f.End, out var e)) return Results.BadRequest("Beginn und Ende im Format JJJJ-MM-TT angeben");
            if (e < s) return Results.BadRequest("Das Ende liegt vor dem Beginn");
            // Mit Kunde gilt das Fenster nur für dessen Releases (Kundenkartei), ohne Kunde für alle.
            var customer = f.Customer?.Trim() ?? "";
            if (customer.Length > Limits.Name) return Results.BadRequest("Kunde ist zu lang");
            var id = db.Write(tx =>
            {
                Customers.Ensure(tx, customer);
                var id = tx.Insert("INSERT INTO freeze_windows(name, start_date, end_date, customer) VALUES($a,$b,$c,$d)", name, f.Start!, f.End!, customer);
                tx.Audit(u.Login(), "Freeze-Fenster angelegt", $"#{id} {name} {f.Start} bis {f.End}" + (customer.Length > 0 ? $", nur Kunde {customer}" : ", alle Kunden"));
                return id;
            });
            return Results.Ok(new { id });
        }).RequireAuthorization(Roles.Admin);

        app.MapDelete("/api/freezes/{id:long}", (long id, ClaimsPrincipal u, Db db) => db.Write(tx =>
        {
            if (tx.Exec("DELETE FROM freeze_windows WHERE id=$a", id) == 0) return Results.NotFound();
            tx.Audit(u.Login(), "Freeze-Fenster entfernt", $"#{id}");
            return Results.Ok();
        })).RequireAuthorization(Roles.Admin);

        app.MapGet("/api/events", (Db db) => db.Query("SELECT id, date, title FROM calendar_events ORDER BY date",
            r => new { id = r.GetInt64(0), date = r.GetString(1), title = r.GetString(2) }));

        app.MapPost("/api/events", (EventIn ev, ClaimsPrincipal u, Db db) =>
        {
            var title = ev.Title?.Trim() ?? "";
            if (title.Length == 0 || title.Length > Limits.Name) return Results.BadRequest("Titel fehlt oder ist zu lang");
            if (!Day(ev.Date, out _)) return Results.BadRequest("Datum im Format JJJJ-MM-TT angeben");
            var id = db.Write(tx =>
            {
                var id = tx.Insert("INSERT INTO calendar_events(date, title) VALUES($a,$b)", ev.Date!, title);
                tx.Audit(u.Login(), "Termin angelegt", $"#{id} {ev.Date} {title}");
                return id;
            });
            return Results.Ok(new { id });
        }).RequireAuthorization(Roles.Admin);

        app.MapDelete("/api/events/{id:long}", (long id, ClaimsPrincipal u, Db db) => db.Write(tx =>
        {
            if (tx.Exec("DELETE FROM calendar_events WHERE id=$a", id) == 0) return Results.NotFound();
            tx.Audit(u.Login(), "Termin entfernt", $"#{id}");
            return Results.Ok();
        })).RequireAuthorization(Roles.Admin);

        app.MapGet("/api/releases/{id:long}/conflicts", (long id, string? date, Db db, IConfiguration cfg) =>
        {
            var r = ReleaseApi.Get(db, id);
            if (r is null) return Results.NotFound();
            if (!Day(date, out var d)) return Results.BadRequest("Datum im Format JJJJ-MM-TT angeben");
            return Results.Ok(Conflicts.Check(d, r.Customer, id, CockpitApi.Freezes(db, r.Customer), Releases(db), Events(db), MaintenanceDays(db, cfg))
                .Select(c => new { ok = c.Ok, text = c.Text }));
        });

        app.MapPut("/api/releases/{id:long}/planned", (long id, PlannedIn p, ClaimsPrincipal u, Db db) =>
        {
            var planned = p.Planned ?? "";
            if (planned.Length > 0 && !Day(planned, out _)) return Results.BadRequest("Datum im Format JJJJ-MM-TT angeben");
            return db.Write(tx =>
            {
                var old = tx.Scalar("SELECT planned FROM releases WHERE id=$a", id) as string;
                if (old is null) return Results.NotFound();
                if (old == planned) return Results.Ok();
                tx.Exec("UPDATE releases SET planned=$a WHERE id=$b", planned, id);
                tx.Audit(u.Login(), "Einführung verschoben", $"Release #{id}: {(old.Length > 0 ? old : "offen")} → {(planned.Length > 0 ? planned : "offen")}");
                // Das Datum gehört zur versiegelten Fassung und zum Gate «Freeze»: nach dem Go braucht ein neues Datum ein neues Go.
                EntryApi.Reopen(tx, id, u.Login());
                EntryApi.ReleaseAuthor(tx, id, u.Login());
                LiveApi.ResetForNewDate(tx, id);
                return Results.Ok();
            });
        }).RequireAuthorization(Roles.Author);
    }
}
