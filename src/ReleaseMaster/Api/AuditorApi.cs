using System.Globalization;
using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record AuditorLinkIn(string? Name, int? Days, string? Customer);

/// <summary>Prüfer-Modus: Nachweis-Paket, Zeitreise und zeitlich begrenzte Lese-Links für die Revision.</summary>
public static class AuditorApi
{
    public const int MaxDays = 90;

    private sealed record Link(string Name, string Customer, string Expires);

    /// <summary>Gültiger Prüfer-Link, sonst null. Jeder Zugriff landet im Audit-Trail.</summary>
    private static Link? Auditor(Db db, HttpContext ctx, string what)
    {
        if (Tokens.FromRequest(ctx) is not { } hash) return null;
        var now = DateTime.UtcNow.ToString("o");
        var link = db.Query("SELECT name, customer, expires FROM auditor_links WHERE token_hash=$a AND revoked_at='' AND expires>$b",
            r => new Link(r.GetString(0), r.GetString(1), r.GetString(2)), hash, now).FirstOrDefault();
        if (link is null) return null;
        db.Write(tx => { tx.Audit("Prüfer " + link.Name, "Prüfer-Zugriff", $"{what} ({link.Customer})"); return 0; });
        return link;
    }

    /// <summary>Gibt es den Link in dieser Datenbank (ohne Eintrag im Audit-Trail)? Für die Wahl der Datenbank im Demo-Modus.</summary>
    private static bool Known(Db db, HttpContext ctx) =>
        Tokens.FromRequest(ctx) is { } hash && db.Query("SELECT 1 FROM auditor_links WHERE token_hash=$a", r => 1, hash).Count > 0;

    private static Db For(DemoMode demo, HttpContext ctx) => demo.ForLink(real => Known(real, ctx));

    /// <summary>Release gehört zum Kunden des Links und hat eine versiegelte Fassung. Sonst sieht der Prüfer es nicht.</summary>
    private static bool Visible(Db db, Link link, long id) =>
        ReleaseApi.Get(db, id) is { } r && r.Customer == link.Customer && DistributionApi.CurrentSeal(db, id) > 0;

    private static IResult Evidence(Db db, long id, bool scoped)
    {
        var r = ReleaseApi.Get(db, id);
        if (r is null) return Results.NotFound();
        var zip = EvidencePack.Build(db, id, scoped);
        if (zip is null) return Http.Fail(409, "Das Release hat noch keine versiegelte Fassung.");
        return Results.File(zip, "application/zip", $"Nachweis-{SafeName(r.Name)}-{r.Version}.zip");
    }

    private static string SafeName(string s) => new(s.Select(c => char.IsLetterOrDigit(c) || c is '-' or '.' ? c : '_').ToArray());

    /// <param name="sealedOnly">Externe Prüfer sehen nur, was versiegelt ist: keine Entwürfe und Änderungen nach der letzten Fassung.</param>
    private static IResult At(Db db, long id, string? ts, bool sealedOnly = false)
    {
        if (ReleaseApi.Get(db, id) is null) return Results.NotFound();
        if (!DateTime.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var when))
            return Results.BadRequest("Zeitpunkt im Format JJJJ-MM-TTThh:mm:ssZ angeben");
        var until = sealedOnly ? db.Query("SELECT ts FROM seals WHERE release_id=$a ORDER BY id DESC LIMIT 1", r => r.GetString(0), id).FirstOrDefault() ?? "" : null;
        return Results.Ok(EvidencePack.At(db, id, when, until));
    }

    private static object Verify(Db db, string? customer = null)
    {
        var mine = customer is null ? null : db.Query("SELECT s.id FROM seals s JOIN releases r ON r.id=s.release_id WHERE r.customer=$a", r => r.GetInt64(0), customer).ToHashSet();
        return new
        {
            audit = db.VerifyAudit(),
            seals = EvidencePack.VerifySeals(db).Where(s => mine is null || mine.Contains(s.Id)).Select(s => new { id = s.Id, ok = s.Ok }),
        };
    }

    public static void Map(WebApplication app)
    {
        // Enthält den ganzen Audit-Trail und die Empfängeradressen: nur für Rollen, die den Audit-Trail auch sonst sehen.
        app.MapGet("/api/releases/{id:long}/evidence", (long id, Db db) => Evidence(db, id, false)).RequireAuthorization(ReleaseMaster.Auth.AuthSetup.AuditPolicy);
        app.MapGet("/api/releases/{id:long}/at", (long id, string? ts, Db db) => At(db, id, ts));
        app.MapGet("/api/verify", (Db db) => Verify(db));

        app.MapGet("/api/auditor-links", (Db db) =>
        {
            var now = DateTime.UtcNow.ToString("o");
            return db.Query("SELECT id, name, expires, created_by, created_at, revoked_at, customer FROM auditor_links ORDER BY id DESC",
                r => new { id = r.GetInt64(0), name = r.GetString(1), expires = r.GetString(2), createdBy = r.GetString(3), createdAt = r.GetString(4),
                    revokedAt = r.GetString(5), customer = r.GetString(6), active = r.GetString(5).Length == 0 && string.CompareOrdinal(r.GetString(2), now) > 0 });
        }).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/auditor-links", (AuditorLinkIn input, ClaimsPrincipal u, Db db, IConfiguration cfg, HttpContext ctx) =>
        {
            var name = input.Name?.Trim() ?? "";
            if (name.Length == 0 || name.Length > Limits.Name) return Results.BadRequest("Name fehlt oder ist zu lang");
            if (input.Days is not (>= 1 and <= MaxDays)) return Results.BadRequest($"Laufzeit 1 bis {MaxDays} Tage");
            var customer = input.Customer?.Trim() ?? "";
            if (customer.Length == 0 || !db.Query("SELECT 1 FROM releases WHERE customer=$a LIMIT 1", r => r.GetInt32(0), customer).Any())
                return Results.BadRequest("Kunde wählen: ein Prüfer-Link gilt für genau einen Kunden");
            var (token, hash) = Tokens.New();
            var expires = DateTime.UtcNow.AddDays(input.Days.Value).ToString("o");
            var id = db.Write(tx =>
            {
                Customers.Ensure(tx, customer);
                var id = tx.Insert("INSERT INTO auditor_links(name, token_hash, expires, created_by, created_at, customer) VALUES($a,$b,$c,$d,$e,$f)",
                    name, hash, expires, u.Login(), DateTime.UtcNow.ToString("o"), customer);
                tx.Audit(u.Login(), "Prüfer-Link erstellt", $"#{id} für {name}, Kunde {customer}, gültig bis {expires}");
                return id;
            });
            return Results.Ok(new { id, expires, url = $"{DistributionApi.BaseUrl(db, cfg, ctx)}/pruefung.html#{token}" });
        }).RequireAuthorization(Roles.Admin);

        app.MapDelete("/api/auditor-links/{id:long}", (long id, ClaimsPrincipal u, Db db) => db.Write(tx =>
        {
            if (tx.Exec("UPDATE auditor_links SET revoked_at=$a WHERE id=$b AND revoked_at=''", DateTime.UtcNow.ToString("o"), id) == 0) return Results.NotFound();
            tx.Audit(u.Login(), "Prüfer-Link widerrufen", $"#{id}");
            return Results.Ok();
        })).RequireAuthorization(Roles.Admin);

        // Öffentlich, nur mit gültigem Prüfer-Link; nur lesen.
        app.MapGet("/api/public/audit", (HttpContext ctx, DemoMode demo) =>
        {
            var db = For(demo, ctx);
            if (Auditor(db, ctx, "Übersicht") is not { } link) return Results.Unauthorized();
            var releases = db.Query("""
                SELECT r.id, r.name, r.customer, s.version, s.ts, s.approved_by, s.hash, r.planned FROM releases r
                JOIN seals s ON s.id = (SELECT MAX(id) FROM seals WHERE release_id=r.id) WHERE r.customer=$a ORDER BY s.ts DESC
                """, r => new { id = r.GetInt64(0), name = r.GetString(1), customer = r.GetString(2), version = r.GetString(3), ts = r.GetString(4),
                    approvedBy = r.GetString(5), hash = r.GetString(6), planned = r.GetString(7) }, link.Customer);
            return Results.Ok(new { name = link.Name, customer = link.Customer, expires = link.Expires, releases });
        }).AllowAnonymous();

        app.MapGet("/api/public/audit/verify", (HttpContext ctx, DemoMode demo) =>
        {
            var db = For(demo, ctx);
            return Auditor(db, ctx, "Kette geprüft") is { } link ? Results.Ok(Verify(db, link.Customer)) : Results.Unauthorized();
        }).AllowAnonymous();

        app.MapGet("/api/public/audit/releases/{id:long}/evidence", (long id, HttpContext ctx, DemoMode demo) =>
        {
            var db = For(demo, ctx);
            return Auditor(db, ctx, $"Nachweis-Paket Release #{id}") is not { } link ? Results.Unauthorized()
                : !Visible(db, link, id) ? Results.NotFound() : Evidence(db, id, true);
        }).AllowAnonymous();

        app.MapGet("/api/public/audit/releases/{id:long}/at", (long id, string? ts, HttpContext ctx, DemoMode demo) =>
        {
            var db = For(demo, ctx);
            return Auditor(db, ctx, $"Zeitreise Release #{id} {ts}") is not { } link ? Results.Unauthorized()
                : !Visible(db, link, id) ? Results.NotFound() : At(db, id, ts, sealedOnly: true);
        }).AllowAnonymous();
    }
}
