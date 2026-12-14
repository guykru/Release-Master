using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record AppTargetIn(string? Name, string? Version);

public sealed record RolloutIn(string? Action, string? Reason);

public sealed record AppHoldIn(string? Until, string? Reason);

/// <summary>Gleiche Applikation bei mehreren Kunden: Übersicht App × Kunde, Zielversion, Entscheid je Kunde und Sperre.</summary>
public static class RolloutApi
{
    public static void Map(WebApplication app)
    {
        // Übersicht: pro Applikationsname eine Zeile, pro Kunde eine Spalte.
        app.MapGet("/api/apps/matrix", (Db db) =>
        {
            var cells = Rollouts.Cells(db);
            var targets = Rollouts.Targets(db);
            var cards = Customers.All(db).ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
            var customers = cells.Where(c => c.Customer.Trim().Length > 0).Select(c => c.Customer.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase).ToList();
            var apps = cells.GroupBy(c => c.AppId).ToDictionary(g => g.Key, g => g.First());
            var names = Apps.All(db).GroupBy(a => a.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
                .Select(g =>
                {
                    targets.TryGetValue(g.Key, out var t);
                    var rows = g.Where(a => apps.ContainsKey(a.Id)).Select(a => apps[a.Id]).ToList();
                    return new
                    {
                        name = g.First().Name.Trim(),
                        target = t?.Version ?? "", targetSource = t?.Source ?? "", targetAt = t?.SetAt ?? "", targetBy = t?.SetBy ?? "",
                        vendor = g.Select(a => a.F["vendor"]).FirstOrDefault(v => v.Length > 0) ?? "",
                        criticality = g.Select(a => a.F["criticality"]).FirstOrDefault(v => v.Length > 0) ?? "",
                        open = rows.Count(c => c.State is Rollouts.Open or Rollouts.Later),
                        cells = rows.Select(c => new
                        {
                            id = c.AppId, customer = c.Customer.Trim(), version = c.Version, state = c.State, label = c.Label, note = c.Note,
                            release = c.ReleaseId > 0 && c.ReleaseName.Length > 0 ? new { id = c.ReleaseId, name = c.ReleaseName, planned = c.ReleasePlanned } : null,
                            holdUntil = c.HoldUntil, holdReason = c.HoldReason, recurring = c.Recurring, reason = c.Reason,
                        }),
                    };
                }).ToList();
            return Results.Ok(new
            {
                customers = customers.Select(c => new
                {
                    name = c,
                    rhythm = cards.TryGetValue(c, out var k) && k.HasRhythm ? $"{Customers.Nths[k.RhythmNth]} {Customers.Weekdays[k.RhythmWeekday]}" : "",
                }),
                apps = names,
            });
        });

        // Zielversion für alle Kunden einer Applikation setzen (leer: entfernen).
        app.MapPut("/api/apps/target", (AppTargetIn input, ClaimsPrincipal u, Db db) =>
        {
            var name = (input.Name ?? "").Trim();
            var version = (input.Version ?? "").Trim();
            if (name.Length is 0 or > 200) return Results.BadRequest("Name fehlt oder ist zu lang.");
            if (version.Length > 200) return Results.BadRequest("Version ist länger als 200 Zeichen.");
            return db.Write(tx =>
            {
                if (tx.Scalar("SELECT name FROM applications WHERE name=$a LIMIT 1", name) is not string stored) return Results.NotFound();
                var old = Rollouts.TargetOf(tx, stored);
                if (version.Length == 0)
                {
                    if (old is null) return Results.Ok();
                    tx.Exec("DELETE FROM app_targets WHERE name=$a", stored);
                    tx.Audit(u.Login(), "Zielversion entfernt", $"{stored}: {old.Version}");
                    return Results.Ok();
                }
                if (old is not null && old.Version == version) return Results.Ok();
                Rollouts.SetTarget(tx, stored, version, $"Von Hand durch {u.Display()}", u.Login());
                return Results.Ok();
            });
        }).RequireAuthorization(Roles.Author);

        // Entscheid für einen Kunden: übernehmen (ins nächste offene Release), auf das übernächste verschieben, auslassen oder zurücksetzen.
        app.MapPost("/api/apps/{id:long}/rollout", (long id, RolloutIn input, ClaimsPrincipal u, Db db) =>
        {
            var action = (input.Action ?? "").Trim().ToLowerInvariant();
            var reason = (input.Reason ?? "").Trim();
            if (action is not ("take" or "later" or "skip" or "reset")) return Results.BadRequest("Unbekannte Aktion.");
            if (reason.Length > Rollouts.MaxReason) return Results.BadRequest($"Begründung ist länger als {Rollouts.MaxReason} Zeichen.");
            if (action == "skip" && reason.Length == 0) return Results.BadRequest("Bitte begründen, warum dieser Kunde die Version auslässt.");
            return db.Write(tx =>
            {
                var a = tx.Read("SELECT name, customer, version, owner, status, hold_until, hold_reason FROM applications WHERE id=$a",
                    r => (Name: r.GetString(0), Customer: r.GetString(1).Trim(), Version: r.GetString(2), Owner: r.GetString(3), Status: r.GetString(4), Hold: r.GetString(5), HoldReason: r.GetString(6)), id).FirstOrDefault();
                if (a.Name is null) return Results.NotFound();
                var t = Rollouts.TargetOf(tx, a.Name);
                if (t is null) return Results.BadRequest("Für diese Applikation ist keine Zielversion gesetzt.");
                if (Rollouts.UpToDate(a.Version, t.Version)) return Results.BadRequest($"{a.Customer} hat {t.Version} bereits.");
                if (a.Customer.Length == 0) return Results.BadRequest("Die Applikation hat keinen Kunden.");
                var who = u.Login();
                switch (action)
                {
                    case "reset":
                        VersionTakeover.UnplanNewVersion(tx, id, t.Version, who);
                        tx.Exec("DELETE FROM app_rollouts WHERE app_id=$a AND version=$b", id, t.Version);
                        tx.Audit(who, "Verteilung zurückgesetzt", $"#{id} {a.Name} {t.Version}, Kunde {a.Customer}: wieder offen");
                        return Results.Ok(new { });
                    case "skip":
                        VersionTakeover.UnplanNewVersion(tx, id, t.Version, who);
                        Rollouts.Decide(tx, id, t.Version, Rollouts.Skipped, 0, reason, who);
                        tx.Audit(who, "Verteilung ausgelassen", $"#{id} {a.Name} {t.Version}, Kunde {a.Customer}: {reason}");
                        return Results.Ok(new { });
                }
                if (a.Status != "Aktiv") return Results.BadRequest("Die Applikation ist bei diesem Kunden ausser Betrieb.");
                var next = Rollouts.NextRelease(tx, a.Customer);
                if (next is not { } rel)
                    return Http.Fail(409, $"{a.Customer} hat kein offenes Release ab heute. Legen Sie eines an; der Autopilot schlägt {a.Name} {t.Version} dort vor.");
                // Wie beim Autopiloten: gesperrt bis nach dem Einführungstag des Release heisst nicht einplanen.
                var holdDay = rel.Planned.Length > 0 ? rel.Planned : DateTime.Now.ToString("yyyy-MM-dd");
                if (action == "take" && a.Hold.Length > 0 && string.CompareOrdinal(a.Hold, holdDay) >= 0)
                    return Http.Fail(409, $"{a.Name} ist bei {a.Customer} bis {a.Hold} gesperrt" + (a.HoldReason.Length > 0 ? $": {a.HoldReason}" : "") + ". Sperre zuerst aufheben.");
                if (action == "later")
                {
                    VersionTakeover.UnplanNewVersion(tx, id, t.Version, who);
                    Rollouts.Decide(tx, id, t.Version, Rollouts.Later, rel.Id, reason, who);
                    tx.Audit(who, "Verteilung verschoben", $"#{id} {a.Name} {t.Version}, Kunde {a.Customer}: nicht in {rel.Name}, erst im Release danach"
                        + (reason.Length > 0 ? $" ({reason})" : ""));
                    return Results.Ok(new { release = rel.Name });
                }
                // Übernehmen: Eintrag wie vom Autopiloten, mit Quelle; er wartet auf die Bestätigung einer Person wie jeder automatische Eintrag.
                var e = Rollouts.EntryFor(a.Name, a.Version, t.Version, a.Owner);
                if (Limits.Check(e) is { } bad) return Results.BadRequest(bad);
                var origin = $"Neue Version · Zielversion {t.Version} von {a.Name}, beim Kunden {(a.Version.Length > 0 ? a.Version : "ohne Version")}";
                if (tx.Scalar("SELECT 1 FROM entries WHERE release_id=$a AND origin=$b", rel.Id, origin) is null)
                {
                    var eid = EntryApi.Create(tx, rel.Id, e, who, $"Release #{rel.Id}, Verteilung {a.Name} {t.Version}");
                    if (eid is null) return Results.NotFound();
                    tx.Exec("UPDATE entries SET origin=$a WHERE id=$b", origin, eid.Value);
                }
                tx.InsertIgnore("release_apps", ["release_id", "app_id"], ["release_id", "app_id"], rel.Id, id);
                // Die Zielversion ist die neue Version dieser Applikation im Release (wird nach der Nachbetrachtung zurückgeschrieben).
                VersionTakeover.PlanNewVersion(tx, rel.Id, id, t.Version);
                Rollouts.Decide(tx, id, t.Version, Rollouts.Planned, rel.Id, "", who);
                tx.Audit(who, "Verteilung eingeplant", $"#{id} {a.Name} {t.Version}, Kunde {a.Customer}: Release #{rel.Id} {rel.Name} ({rel.Planned})");
                return Results.Ok(new { release = rel.Name, releaseId = rel.Id });
            });
        }).RequireAuthorization(Roles.Author);

        // Sperre einer Zuordnung: der Kunde bleibt auf seiner Version (Freeze, eigene Abnahme), ohne die anderen aufzuhalten.
        app.MapPut("/api/apps/{id:long}/hold", (long id, AppHoldIn input, ClaimsPrincipal u, Db db) =>
        {
            var until = (input.Until ?? "").Trim();
            var reason = (input.Reason ?? "").Trim();
            if (until.Length > 0 && !DateOnly.TryParseExact(until, "yyyy-MM-dd", out _)) return Results.BadRequest("Datum im Format JJJJ-MM-TT angeben.");
            if (until.Length > 0 && string.CompareOrdinal(until, DateTime.Now.ToString("yyyy-MM-dd")) < 0) return Results.BadRequest("Das Datum liegt in der Vergangenheit.");
            if (until.Length > 0 && reason.Length == 0) return Results.BadRequest("Bitte einen Grund für die Sperre angeben.");
            if (reason.Length > Rollouts.MaxReason) return Results.BadRequest($"Grund ist länger als {Rollouts.MaxReason} Zeichen.");
            return db.Write(tx =>
            {
                var a = tx.Read("SELECT name, customer, hold_until FROM applications WHERE id=$a", r => (Name: r.GetString(0), Customer: r.GetString(1), Until: r.GetString(2)), id).FirstOrDefault();
                if (a.Name is null) return Results.NotFound();
                if (until.Length == 0 && a.Until.Length == 0) return Results.Ok();
                tx.Exec("UPDATE applications SET hold_until=$a, hold_reason=$b WHERE id=$c", until, until.Length > 0 ? reason : "", id);
                tx.Audit(u.Login(), until.Length > 0 ? "Applikation gesperrt" : "Sperre aufgehoben",
                    $"#{id} {a.Name} ({a.Customer})" + (until.Length > 0 ? $" bis {until}: {reason}" : ""));
                return Results.Ok();
            });
        }).RequireAuthorization(Roles.Author);
    }
}
