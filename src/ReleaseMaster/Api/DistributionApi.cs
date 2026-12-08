using System.Net.Mail;
using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record RecipientIn(string? Name, string? Email, string? Audience);
public sealed record QuestionIn(string? Text);

/// <summary>Verteilen an Empfänger je Zielgruppe und deren Kenntnisnahme über einen persönlichen Link.</summary>
public static class DistributionApi
{
    public static readonly Dictionary<string, string> Audiences = new() { ["it"] = "IT-Betrieb", ["fach"] = "Fachbereich", ["mgmt"] = "Management" };

    /// <summary>Adresse der App für Links in E-Mails: Einstellung General:BaseUrl, sonst die Adresse dieser Anfrage.</summary>
    public static string BaseUrl(Db db, IConfiguration cfg, HttpContext ctx) =>
        AdminApi.Setting(db, cfg, "General:BaseUrl") is { Length: > 0 } b ? b.TrimEnd('/') : $"{ctx.Request.Scheme}://{ctx.Request.Host}";

    private sealed record Rcpt(long Id, long ReleaseId, string Name, string Email, string Audience, string SentAt, string OpenedAt, string AckAt, string Question, string QuestionAt);

    private const string Cols = "id, release_id, name, email, audience, sent_at, opened_at, ack_at, question, question_at";
    private static Rcpt Read(Microsoft.Data.Sqlite.SqliteDataReader r) => new(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4),
        r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9));

    private static Rcpt? ByToken(Db db, HttpContext ctx) =>
        Tokens.FromRequest(ctx) is { } h ? db.Query($"SELECT {Cols} FROM recipients WHERE token_hash=$a", Read, h).FirstOrDefault() : null;

    public sealed record View(object Head, List<object> Items);

    /// <summary>Inhalt der zuletzt versiegelten Fassung für eine Zielgruppe.</summary>
    public static View? AudienceView(Db db, long releaseId, string audience)
    {
        var content = db.Query("SELECT content FROM seals WHERE release_id=$a ORDER BY id DESC LIMIT 1", r => r.GetString(0), releaseId).FirstOrDefault();
        return content is null ? null : AudienceView(Seal.Parse(content), audience);
    }

    public static View AudienceView(SealedRelease s, string audience)
    {
        IEnumerable<SealedEntry> list = s.Entries;
        if (audience == "mgmt") list = list.Where(e => e.Risk is "Mittel" or "Hoch" || e.Category == "Breaking Change");
        var items = list.Select(e => (object)new
        {
            title = e.Title, category = e.Category, risk = audience == "fach" ? "" : e.Risk,
            text = audience switch
            {
                "fach" => e.TextBusiness.Length > 0 ? e.TextBusiness : e.Description,
                "mgmt" => !string.IsNullOrEmpty(e.TextMgmt) ? e.TextMgmt : e.TextBusiness.Length > 0 ? e.TextBusiness : e.Description,
                _ => e.Description,
            },
            tech = audience == "it" ? string.Join(" · ", new[] { e.TextTech, e.Impact.Length > 0 ? "Betroffen: " + e.Impact : "" }.Where(x => x.Length > 0)) : "",
            reference = audience == "it" ? e.Reference : "",
        }).ToList();
        return new View(new { name = s.Name, customer = s.Customer, version = s.Version, planned = s.Planned, ts = s.Ts, approvedBy = s.ApprovedBy }, items);
    }

    private static List<object> Issue(Db db, IConfiguration cfg, HttpContext ctx, Mailer mailer, long releaseId, string user, IEnumerable<Rcpt> who, string action, ref int mailed)
    {
        var links = new List<object>();
        var baseUrl = BaseUrl(db, cfg, ctx);
        var r = ReleaseApi.Get(db, releaseId)!;
        foreach (var p in who)
        {
            var (token, hash) = Tokens.New();
            var url = $"{baseUrl}/empfang.html#{token}";
            db.Write(tx =>
            {
                tx.Exec("UPDATE recipients SET token_hash=$a, sent_at=$b WHERE id=$c", hash, DateTime.UtcNow.ToString("o"), p.Id);
                tx.Audit(user, action, $"Release #{releaseId}, Empfänger #{p.Id} {p.Email} ({Audiences[p.Audience]})");
                return 0;
            });
            if (mailer.Configured)
            {
                mailer.Send(p.Email, $"Release-Info: {r.Name}",
                    $"Guten Tag {p.Name}\n\nDas Release «{r.Name}» ist freigegeben. Unter diesem persönlichen Link sehen Sie, was sich für Sie ändert, " +
                    $"und können die Kenntnisnahme bestätigen:\n\n{url}\n\nBitte leiten Sie diesen Link nicht weiter.\n");
                mailed++;
            }
            else links.Add(new { name = p.Name, email = p.Email, url });
        }
        return links;
    }

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/releases/{id:long}/recipients", (long id, Db db) => db.Query($"SELECT {Cols} FROM recipients WHERE release_id=$a ORDER BY audience, name", Read, id)
            .Select(p => new { p.Id, p.Name, p.Email, p.Audience, audienceLabel = Audiences[p.Audience], p.SentAt, p.OpenedAt, p.AckAt, p.Question, p.QuestionAt }));

        app.MapGet("/api/releases/{id:long}/preview", (long id, string? audience, Db db) =>
        {
            if (!Audiences.ContainsKey(audience ?? "")) return Results.BadRequest("Zielgruppe muss it, fach oder mgmt sein");
            var view = AudienceView(db, id, audience!);
            return view is null ? Results.NotFound() : Results.Ok(new { release = view.Head, items = view.Items });
        });

        app.MapPost("/api/releases/{id:long}/recipients", (long id, RecipientIn input, ClaimsPrincipal u, Db db) =>
        {
            var name = input.Name?.Trim() ?? "";
            var email = input.Email?.Trim() ?? "";
            var audience = input.Audience ?? "";
            if (name.Length == 0 || name.Length > Limits.Name) return Results.BadRequest("Name fehlt oder ist zu lang");
            if (email.Length > Limits.Name || !MailAddress.TryCreate(email, out _)) return Results.BadRequest("Ungültige E-Mail-Adresse");
            if (!Audiences.ContainsKey(audience)) return Results.BadRequest("Zielgruppe muss it, fach oder mgmt sein");
            if (ReleaseApi.Get(db, id) is null) return Results.NotFound();
            var rid = db.Write(tx =>
            {
                var rid = tx.Insert("INSERT INTO recipients(release_id, name, email, audience) VALUES($a,$b,$c,$d)", id, name, email, audience);
                tx.Audit(u.Login(), "Empfänger hinzugefügt", $"Release #{id}, {email} ({Audiences[audience]})");
                return rid;
            });
            return Results.Ok(new { id = rid });
        }).RequireAuthorization(Roles.Author);

        app.MapDelete("/api/recipients/{id:long}", (long id, ClaimsPrincipal u, Db db) => db.Write(tx =>
        {
            var email = tx.Scalar("SELECT email FROM recipients WHERE id=$a", id) as string;
            if (email is null) return Results.NotFound();
            tx.Exec("DELETE FROM recipients WHERE id=$a", id);
            tx.Audit(u.Login(), "Empfänger entfernt", $"#{id} {email}");
            return Results.Ok();
        })).RequireAuthorization(Roles.Author);

        app.MapPost("/api/releases/{id:long}/send", (long id, ClaimsPrincipal u, Db db, IConfiguration cfg, HttpContext ctx, Mailer mailer) =>
        {
            var r = ReleaseApi.Get(db, id);
            if (r is null) return Results.NotFound();
            if (r.Status != Statuses.Approved) return Http.Fail(409, "Verteilen geht erst nach dem Go, wenn die Fassung versiegelt ist.");
            var open = db.Query($"SELECT {Cols} FROM recipients WHERE release_id=$a AND sent_at=''", Read, id);
            var mailed = 0;
            try
            {
                var links = Issue(db, cfg, ctx, mailer, id, u.Login(), open, "Verteilt", ref mailed);
                return Results.Ok(new { sent = open.Count, mailed, links });
            }
            catch (SmtpException e) { return Http.Fail(502, "Der Mailserver hat nicht geantwortet: " + e.Message); }
        }).RequireAuthorization(Roles.Author);

        app.MapPost("/api/releases/{id:long}/remind", (long id, ClaimsPrincipal u, Db db, IConfiguration cfg, HttpContext ctx, Mailer mailer) =>
        {
            if (ReleaseApi.Get(db, id) is null) return Results.NotFound();
            var open = db.Query($"SELECT {Cols} FROM recipients WHERE release_id=$a AND sent_at<>'' AND ack_at=''", Read, id);
            var mailed = 0;
            try
            {
                var links = Issue(db, cfg, ctx, mailer, id, u.Login(), open, "Erinnert", ref mailed);
                return Results.Ok(new { sent = open.Count, mailed, links });
            }
            catch (SmtpException e) { return Http.Fail(502, "Der Mailserver hat nicht geantwortet: " + e.Message); }
        }).RequireAuthorization(Roles.Author);

        // Öffentliche Seite für Empfänger: nur mit gültigem persönlichem Link.
        app.MapGet("/api/public/recipient", (HttpContext ctx, Db db) =>
        {
            var p = ByToken(db, ctx);
            if (p is null) return Results.Unauthorized();
            if (p.OpenedAt.Length == 0)
                db.Write(tx =>
                {
                    tx.Exec("UPDATE recipients SET opened_at=$a WHERE id=$b AND opened_at=''", DateTime.UtcNow.ToString("o"), p.Id);
                    tx.Audit("Empfänger " + p.Email, "Release-Info geöffnet", $"Release #{p.ReleaseId}");
                    return 0;
                });
            var view = AudienceView(db, p.ReleaseId, p.Audience);
            if (view is null) return Results.NotFound();
            return Results.Ok(new { p.Name, p.Audience, audienceLabel = Audiences[p.Audience], p.AckAt, p.Question, release = view.Head, items = view.Items });
        }).AllowAnonymous();

        app.MapPost("/api/public/recipient/ack", (HttpContext ctx, Db db) =>
        {
            var p = ByToken(db, ctx);
            if (p is null) return Results.Unauthorized();
            var ts = p.AckAt;
            if (ts.Length == 0)
            {
                ts = DateTime.UtcNow.ToString("o");
                db.Write(tx =>
                {
                    tx.Exec("UPDATE recipients SET ack_at=$a, opened_at=CASE WHEN opened_at='' THEN $a ELSE opened_at END WHERE id=$b", ts, p.Id);
                    tx.Audit("Empfänger " + p.Email, "Kenntnisnahme bestätigt", $"Release #{p.ReleaseId}, Empfänger #{p.Id} ({Audiences[p.Audience]})");
                    return 0;
                });
            }
            return Results.Ok(new { ackAt = ts });
        }).AllowAnonymous();

        app.MapPost("/api/public/recipient/question", (QuestionIn q, HttpContext ctx, Db db) =>
        {
            var p = ByToken(db, ctx);
            if (p is null) return Results.Unauthorized();
            var text = q.Text?.Trim() ?? "";
            if (text.Length == 0 || text.Length > Limits.Text) return Results.BadRequest("Frage fehlt oder ist zu lang");
            db.Write(tx =>
            {
                tx.Exec("UPDATE recipients SET question=$a, question_at=$b WHERE id=$c", text, DateTime.UtcNow.ToString("o"), p.Id);
                tx.Audit("Empfänger " + p.Email, "Frage gestellt", $"Release #{p.ReleaseId}, Empfänger #{p.Id}");
                return 0;
            });
            return Results.Ok();
        }).AllowAnonymous();
    }
}
