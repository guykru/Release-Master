using System.Globalization;
using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record AuditorLinkIn(string? Name, int? Days);

/// <summary>Prüfer-Modus: Nachweis-Paket, Zeitreise und zeitlich begrenzte Lese-Links für die Revision.</summary>
public static class AuditorApi
{
    public const int MaxDays = 90;

    /// <summary>Name des Prüfers zu einem gültigen Link, sonst null. Jeder Zugriff landet im Audit-Trail.</summary>
    private static string? Auditor(Db db, HttpContext ctx, string what)
    {
        if (Tokens.FromRequest(ctx) is not { } hash) return null;
        var now = DateTime.UtcNow.ToString("o");
        var name = db.Query("SELECT name FROM auditor_links WHERE token_hash=$a AND revoked_at='' AND expires>$b", r => r.GetString(0), hash, now).FirstOrDefault();
        if (name is null) return null;
        db.Write(tx => { tx.Audit("Prüfer " + name, "Prüfer-Zugriff", what); return 0; });
        return name;
    }

    private static IResult Evidence(Db db, long id, string? name)
    {
        var r = ReleaseApi.Get(db, id);
        if (r is null) return Results.NotFound();
        var zip = EvidencePack.Build(db, id);
        if (zip is null) return Http.Fail(409, "Das Release hat noch keine versiegelte Fassung.");
        return Results.File(zip, "application/zip", $"Nachweis-{SafeName(r.Name)}-{r.Version}.zip");
    }

    private static string SafeName(string s) => new(s.Select(c => char.IsLetterOrDigit(c) || c is '-' or '.' ? c : '_').ToArray());

    private static IResult At(Db db, long id, string? ts)
    {
        if (ReleaseApi.Get(db, id) is null) return Results.NotFound();
        if (!DateTime.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var when))
            return Results.BadRequest("Zeitpunkt im Format JJJJ-MM-TTThh:mm:ssZ angeben");
        return Results.Ok(EvidencePack.At(db, id, when));
    }

    private static object Verify(Db db) => new
    {
        audit = db.VerifyAudit(),
        seals = EvidencePack.VerifySeals(db).Select(s => new { id = s.Id, ok = s.Ok }),
    };

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/releases/{id:long}/evidence", (long id, Db db) => Evidence(db, id, null));
        app.MapGet("/api/releases/{id:long}/at", (long id, string? ts, Db db) => At(db, id, ts));
        app.MapGet("/api/verify", (Db db) => Verify(db));

        app.MapGet("/api/auditor-links", (Db db) =>
        {
            var now = DateTime.UtcNow.ToString("o");
            return db.Query("SELECT id, name, expires, created_by, created_at, revoked_at FROM auditor_links ORDER BY id DESC",
                r => new { id = r.GetInt64(0), name = r.GetString(1), expires = r.GetString(2), createdBy = r.GetString(3), createdAt = r.GetString(4),
                    revokedAt = r.GetString(5), active = r.GetString(5).Length == 0 && string.CompareOrdinal(r.GetString(2), now) > 0 });
        }).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/auditor-links", (AuditorLinkIn input, ClaimsPrincipal u, Db db, IConfiguration cfg, HttpContext ctx) =>
        {
            var name = input.Name?.Trim() ?? "";
            if (name.Length == 0 || name.Length > Limits.Name) return Results.BadRequest("Name fehlt oder ist zu lang");
            if (input.Days is not (>= 1 and <= MaxDays)) return Results.BadRequest($"Laufzeit 1 bis {MaxDays} Tage");
            var (token, hash) = Tokens.New();
            var expires = DateTime.UtcNow.AddDays(input.Days.Value).ToString("o");
            var id = db.Write(tx =>
            {
                var id = tx.Insert("INSERT INTO auditor_links(name, token_hash, expires, created_by, created_at) VALUES($a,$b,$c,$d,$e)",
                    name, hash, expires, u.Login(), DateTime.UtcNow.ToString("o"));
                tx.Audit(u.Login(), "Prüfer-Link erstellt", $"#{id} für {name}, gültig bis {expires}");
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
        app.MapGet("/api/public/audit", (HttpContext ctx, Db db) =>
        {
            if (Auditor(db, ctx, "Übersicht") is not { } name) return Results.Unauthorized();
            var expires = db.Query("SELECT expires FROM auditor_links WHERE token_hash=$a", r => r.GetString(0), Tokens.FromRequest(ctx)!).Single();
            var releases = db.Query("""
                SELECT r.id, r.name, r.customer, s.version, s.ts, s.approved_by, s.hash, r.planned FROM releases r
                JOIN seals s ON s.id = (SELECT MAX(id) FROM seals WHERE release_id=r.id) ORDER BY s.ts DESC
                """, r => new { id = r.GetInt64(0), name = r.GetString(1), customer = r.GetString(2), version = r.GetString(3), ts = r.GetString(4),
                    approvedBy = r.GetString(5), hash = r.GetString(6), planned = r.GetString(7) });
            return Results.Ok(new { name, expires, releases });
        }).AllowAnonymous();

        app.MapGet("/api/public/audit/verify", (HttpContext ctx, Db db) =>
            Auditor(db, ctx, "Kette geprüft") is null ? Results.Unauthorized() : Results.Ok(Verify(db))).AllowAnonymous();

        app.MapGet("/api/public/audit/releases/{id:long}/evidence", (long id, HttpContext ctx, Db db) =>
            Auditor(db, ctx, $"Nachweis-Paket Release #{id}") is { } name ? Evidence(db, id, name) : Results.Unauthorized()).AllowAnonymous();

        app.MapGet("/api/public/audit/releases/{id:long}/at", (long id, string? ts, HttpContext ctx, Db db) =>
            Auditor(db, ctx, $"Zeitreise Release #{id} {ts}") is null ? Results.Unauthorized() : At(db, id, ts)).AllowAnonymous();
    }
}
