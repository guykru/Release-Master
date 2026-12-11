using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record ArchiveDeleteIn(string? Confirm, string? Reason);

/// <summary>
/// Archivierte Releases löschen, im Vier-Augen-Prinzip (Entscheid Guy, 11.12.2026): Eine administrierende Person beantragt
/// mit Name und Grund, eine zweite bestätigt. Gibt es keine zweite aktive administrierende Person, wird sofort gelöscht
/// (wie bei den anderen Vier-Augen-Einstellungen) und das im Audit-Trail vermerkt.
/// Für jede versiegelte Fassung bleibt ein unveränderlicher Platzhalter mit Prüfwert und Vorgänger-Prüfwert:
/// die Kette der Fassungen bleibt so lückenlos prüfbar. Der Audit-Trail wird nur ergänzt.
/// </summary>
public static class ArchiveDeleteApi
{
    public const int MinReason = 10;

    public sealed record Request(string By, string At, string Reason);

    public static Request? Pending(Db db, long id) => db.Query(
        "SELECT delete_requested_by, delete_requested_at, delete_reason FROM releases WHERE id=$a AND delete_requested_by<>''",
        r => new Request(r.GetString(0), r.GetString(1), r.GetString(2)), id).FirstOrDefault();

    /// <summary>Freigegeben und nicht archiviert: Auf diesem Weg nicht löschbar, weder beim Antrag noch beim Bestätigen.</summary>
    private static bool Protected(Db db, ReleaseRow r) => !Archived(db, r.Id) && r.Status == Statuses.Approved;

    /// <summary>Mit einer neuen Freigabe verfällt ein offener Löschantrag: Er galt dem Entwurf, nicht der neuen Fassung.</summary>
    internal static void DropOnSeal(Db.Tx tx, ReleaseRow r, string user)
    {
        var by = tx.Read("SELECT delete_requested_by FROM releases WHERE id=$a AND delete_requested_by<>''", x => x.GetString(0), r.Id).FirstOrDefault();
        if (by is null) return;
        tx.Exec("UPDATE releases SET delete_requested_by='', delete_requested_at='', delete_reason='' WHERE id=$a", r.Id);
        tx.Audit(user, "Löschantrag verfallen", $"Release #{r.Id} «{r.Name}», beantragt von {by}: Das Release wurde neu freigegeben");
    }

    /// <summary>Wie der Vorgang im Audit-Trail heisst: Ein wieder geöffneter Entwurf war nie archiviert.</summary>
    private static string Kind(bool archived, bool capital = false) =>
        archived ? (capital ? "Archiviertes Release" : "archiviertes Release") : (capital ? "Versiegelter Entwurf" : "versiegelter Entwurf");

    private static bool Archived(Db db, long id) =>
        db.Query("SELECT archived_at FROM releases WHERE id=$a", r => r.GetString(0), id).FirstOrDefault() is { Length: > 0 };

    public static void Map(WebApplication app)
    {
        app.MapPost("/api/releases/{id:long}/delete-request", (long id, ArchiveDeleteIn? input, ClaimsPrincipal u, Db db) =>
        {
            var me = u.Login();
            var reason = (input?.Reason ?? "").Trim();
            if (reason.Length < MinReason) return Results.BadRequest($"Bitte einen Grund angeben, mindestens {MinReason} Zeichen. Er steht im Audit-Trail.");
            if (reason.Length > Limits.Text) return Results.BadRequest("Der Grund ist zu lang.");
            return db.Write(tx =>
            {
                var r = ReleaseApi.Get(db, id);
                if (r is null) return Results.NotFound();
                // Archivierte Releases, und wieder geöffnete Entwürfe mit versiegelter Fassung (die lassen sich nicht archivieren).
                if (Protected(db, r)) return Http.Fail(409, "Löschen auf diesem Weg geht nur für archivierte Releases oder wieder geöffnete Entwürfe. Archivieren Sie dieses Release zuerst.");
                if ((input?.Confirm ?? "") != r.Name) return Results.BadRequest("Zur Bestätigung den Namen des Release genau eingeben.");
                if (Pending(db, id) is { } p) return Http.Fail(409, $"Die Löschung ist bereits von {p.By} beantragt und wartet auf Bestätigung.");
                var archived = Archived(db, id);
                if (!AdminApi.OtherAdminExists(db, me))
                {
                    // Allein löschen geht nur nach dem regulären Weg (freigeben, Nachbetrachtung, archivieren). Sonst liesse
                    // sich ein freigegebenes Release durch blosses Wiederöffnen von einer Person allein entfernen.
                    if (!archived) return Http.Fail(409, "Einen wieder geöffneten Entwurf mit versiegelter Fassung löscht nur, wer eine zweite administrierende Person zur Bestätigung hat. Allein: das Release neu freigeben, archivieren und dann löschen.");
                    Delete(tx, r, me, me, reason, alone: true);
                    return Results.Ok(new { deleted = true });
                }
                tx.Exec("UPDATE releases SET delete_requested_by=$a, delete_requested_at=$b, delete_reason=$c WHERE id=$d",
                    me, DateTime.UtcNow.ToString("o"), reason, id);
                tx.Audit(me, $"Löschung {Kind(archived)} beantragt",
                    $"Release #{id} «{r.Name}», Kunde {Customer(r)}, Grund: {reason}. Wartet auf eine zweite administrierende Person");
                return Results.Ok(new { deleted = false });
            });
        }).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/releases/{id:long}/delete-confirm", (long id, ArchiveDeleteIn? input, ClaimsPrincipal u, Db db) =>
        {
            var me = u.Login();
            return db.Write(tx =>
            {
                var r = ReleaseApi.Get(db, id);
                if (r is null) return Results.NotFound();
                if (Pending(db, id) is not { } p) return Http.Fail(409, "Für dieses Release wartet keine Löschung auf Bestätigung.");
                if (p.By.Equals(me, StringComparison.OrdinalIgnoreCase)) return Http.Fail(403, "Bestätigen muss eine andere administrierende Person.");
                // Dieselbe Regel wie beim Antrag: Seit dem Antrag kann das Release neu freigegeben worden sein.
                if (Protected(db, r)) return Http.Fail(409, "Das Release ist inzwischen freigegeben. Der Löschantrag gilt nicht mehr; archivieren Sie das Release zuerst.");
                if ((input?.Confirm ?? "") != r.Name) return Results.BadRequest("Zur Bestätigung den Namen des Release genau eingeben.");
                Delete(tx, r, p.By, me, p.Reason, alone: false);
                return Results.Ok(new { deleted = true });
            });
        }).RequireAuthorization(Roles.Admin);

        // Zurückziehen (wer beantragt hat) oder ablehnen (eine andere administrierende Person).
        app.MapDelete("/api/releases/{id:long}/delete-request", (long id, ClaimsPrincipal u, Db db) =>
        {
            var me = u.Login();
            return db.Write(tx =>
            {
                var r = ReleaseApi.Get(db, id);
                if (r is null) return Results.NotFound();
                if (Pending(db, id) is not { } p) return Http.Fail(409, "Für dieses Release wartet keine Löschung auf Bestätigung.");
                tx.Exec("UPDATE releases SET delete_requested_by='', delete_requested_at='', delete_reason='' WHERE id=$a", id);
                var own = p.By.Equals(me, StringComparison.OrdinalIgnoreCase);
                tx.Audit(me, $"Löschung {Kind(Archived(db, id))} " + (own ? "zurückgezogen" : "abgelehnt"),
                    $"Release #{id} «{r.Name}», beantragt von {p.By}");
                return Results.Ok();
            });
        }).RequireAuthorization(Roles.Admin);
    }

    private static string Customer(ReleaseRow r) => r.Customer.Length > 0 ? r.Customer : "ohne";

    /// <summary>Platzhalter schreiben, dann alles entfernen. Läuft in einer Transaktion: scheitert etwas, bleibt alles stehen.</summary>
    private static void Delete(Db.Tx tx, ReleaseRow r, string requestedBy, string deletedBy, string reason, bool alone)
    {
        var now = DateTime.UtcNow.ToString("o");
        var kind = Kind(tx.Read("SELECT archived_at FROM releases WHERE id=$a", x => x.GetString(0), r.Id).FirstOrDefault() is { Length: > 0 }, capital: true);
        var seals = tx.Read("SELECT id, version, ts, approved_by, hash, prev_hash FROM seals WHERE release_id=$a ORDER BY id",
            x => (Id: x.GetInt64(0), Version: x.GetString(1), Ts: x.GetString(2), By: x.GetString(3), Hash: x.GetString(4), Prev: x.GetString(5)), r.Id);
        foreach (var s in seals)
            tx.Exec("""
                INSERT INTO seal_tombstones(seal_id, release_id, release_name, customer, version, ts, approved_by, hash, prev_hash,
                  deleted_at, requested_by, deleted_by, reason) VALUES($a,$b,$c,$d,$e,$f,$g,$h,$i,$j,$k,$l,$m)
                """, s.Id, r.Id, r.Name, r.Customer, s.Version, s.Ts, s.By, s.Hash, s.Prev, now, requestedBy, deletedBy, reason);
        var entries = ReleaseApi.Purge(tx, r.Id);
        var who = alone ? $"gelöscht von {deletedBy} ohne zweite Person (keine andere aktive administrierende Person)"
            : $"beantragt von {requestedBy}, bestätigt von {deletedBy}";
        tx.Audit(deletedBy, kind + " gelöscht",
            $"Release #{r.Id} «{r.Name}», Kunde {Customer(r)}, {entries} Einträge, {who}. Grund: {reason}. "
            + "Fassungen (Platzhalter mit Prüfwert bleiben in der Kette): "
            + (seals.Count == 0 ? "keine" : string.Join("; ", seals.Select(s => $"#{s.Id} {s.Version} {s.Hash}"))));
    }
}
