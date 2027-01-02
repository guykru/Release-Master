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
    /// <summary>Verteilen und Erinnern laufen je Release nacheinander: Zwei gleichzeitige Klicks schickten sonst jedem
    /// Empfänger zwei Links, von denen nur der zweite gilt.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, object> Sending = new();

    /// <summary>Fragen je Empfänger und Stunde: Jede schreibt eine Zeile in den unveränderlichen Audit-Trail.</summary>
    private const int QuestionsPerHour = 5;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Start, int Count)> Asked = new();

    private static bool MayAsk(string key)
    {
        var now = AppClock.UtcNow;
        if (Asked.Count > 5000) foreach (var old in Asked.Where(x => x.Value.Start < now.AddHours(-1)).Select(x => x.Key).ToList()) Asked.TryRemove(old, out _);
        var next = Asked.AddOrUpdate(key, _ => (now, 1), (_, v) => v.Start < now.AddHours(-1) ? (now, 1) : (v.Start, v.Count + 1));
        return next.Count <= QuestionsPerHour;
    }

    public static readonly Dictionary<string, string> Audiences = new() { ["it"] = "IT-Betrieb", ["fach"] = "Fachbereich", ["mgmt"] = "Management" };

    /// <summary>Adresse der App für Links in E-Mails: Einstellung General:BaseUrl, sonst die Adresse dieser Anfrage.</summary>
    public static string BaseUrl(Db db, IConfiguration cfg, HttpContext ctx) =>
        AdminApi.Setting(db, cfg, "General:BaseUrl") is { Length: > 0 } b ? b.TrimEnd('/') : $"{ctx.Request.Scheme}://{ctx.Request.Host}";

    private sealed record Rcpt(long Id, long ReleaseId, string Name, string Email, string Audience, string SentAt, string OpenedAt, string AckAt, string Question, string QuestionAt);

    private const string Cols = "id, release_id, name, email, audience, sent_at, opened_at, ack_at, question, question_at";
    private static Rcpt Read(System.Data.Common.DbDataReader r) => new(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4),
        r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9));

    /// <summary>So lange gilt ein persönlicher Link. Danach braucht es «Erinnern» oder eine neue Verteilung.</summary>
    public const int LinkDays = 90;

    private static Rcpt? ByToken(Db db, HttpContext ctx) =>
        Tokens.FromRequest(ctx) is { } h
            ? db.Query($"SELECT {Cols} FROM recipients WHERE token_hash=$a AND token_at>$b", Read, h, AppClock.UtcNow.AddDays(-LinkDays).ToString("o")).FirstOrDefault()
            : null;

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

    /// <summary>Id der jüngsten versiegelten Fassung, 0 ohne Siegel.</summary>
    public static long CurrentSeal(Db db, long releaseId) =>
        db.Query("SELECT COALESCE(MAX(id), 0) FROM seals WHERE release_id=$a", x => x.GetInt64(0), releaseId).Single();

    /// <summary>Versand bricht ab; die bis dahin verschickten Mails sind festgehalten, der Rest bleibt offen.</summary>
    private sealed class MailFailed(int done, int total, string message) : Exception(message)
    {
        public int Done { get; } = done;
        public int Total { get; } = total;
    }

    private static List<object> Issue(Db db, IConfiguration cfg, HttpContext ctx, Mailer mailer, long releaseId, string user, IReadOnlyList<Rcpt> who, string action, ref int mailed)
    {
        var links = new List<object>();
        var baseUrl = BaseUrl(db, cfg, ctx);
        var r = ReleaseApi.Get(db, releaseId)!;
        var seal = CurrentSeal(db, releaseId);
        var useMail = mailer.Configured;
        foreach (var p in who)
        {
            var (token, hash) = Tokens.New();
            var url = $"{baseUrl}/empfang.html#{token}";
            // Erst senden, dann festhalten: scheitert die Mail, bleibt der Empfänger offen und der alte Link gültig.
            if (useMail)
            {
                try
                {
                    mailer.Send(p.Email, $"Release-Info: {r.Name}",
                        $"Guten Tag {p.Name}\n\nDas Release «{r.Name}» ist freigegeben. Unter diesem persönlichen Link sehen Sie, was sich für Sie ändert, " +
                        $"und können die Kenntnisnahme bestätigen:\n\n{url}\n\nBitte leiten Sie diesen Link nicht weiter.\n");
                }
                catch (Exception e) when (e is SmtpException or FormatException or InvalidOperationException or IOException)
                {
                    throw new MailFailed(mailed, who.Count, e.Message);
                }
            }
            db.Write(tx =>
            {
                // Neue Fassung: frühere Öffnung, Bestätigung und Frage gelten nicht mehr (sie bleiben im Audit-Trail).
                tx.Exec("""
                    UPDATE recipients SET token_hash=$a, sent_at=$b, token_at=$b,
                      opened_at=CASE WHEN seal_id=$c THEN opened_at ELSE '' END, ack_at=CASE WHEN seal_id=$c THEN ack_at ELSE '' END,
                      question=CASE WHEN seal_id=$c THEN question ELSE '' END, question_at=CASE WHEN seal_id=$c THEN question_at ELSE '' END,
                      seal_id=$c
                    WHERE id=$d
                    """, hash, AppClock.UtcNow.ToString("o"), seal, p.Id);
                tx.Audit(user, action, $"Release #{releaseId}, Empfänger #{p.Id} {p.Email} ({Audiences[p.Audience]}), Fassung #{seal}");
                return 0;
            });
            if (useMail) mailed++;
            else links.Add(new { name = p.Name, email = p.Email, url });
        }
        return links;
    }

    private static IResult MailError(MailFailed e) => Http.Fail(502,
        $"Der Versand ist abgebrochen: {e.Message} {e.Done} von {e.Total} Mails sind verschickt. Die übrigen Empfänger bleiben offen; prüfen Sie die Einstellungen unter E-Mail und verteilen Sie erneut.");

    public static void Map(WebApplication app)
    {
        // Stand je Empfänger für die aktuelle Fassung. Wer nur eine frühere Fassung erhalten hat (Release wieder geöffnet
        // und neu versiegelt), gilt wie beim Verteilen als offen: «earlier» sagt der Seite, dass schon einmal etwas ging.
        app.MapGet("/api/releases/{id:long}/recipients", (long id, Db db) =>
        {
            var current = CurrentSeal(db, id);
            return db.Query($"SELECT {Cols}, seal_id FROM recipients WHERE release_id=$a ORDER BY audience, name", r => (P: Read(r), Seal: r.GetInt64(10)), id)
                .Select(x =>
                {
                    var p = x.P;
                    var earlier = p.SentAt.Length > 0 && x.Seal != current;
                    return new
                    {
                        p.Id, p.Name, p.Email, p.Audience, audienceLabel = Audiences[p.Audience],
                        SentAt = earlier ? "" : p.SentAt, OpenedAt = earlier ? "" : p.OpenedAt, AckAt = earlier ? "" : p.AckAt,
                        Question = earlier ? "" : p.Question, QuestionAt = earlier ? "" : p.QuestionAt, earlier,
                    };
                });
        }).RequireAuthorization(AuthSetup.WorkPolicy);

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
            if (Workflow.OnlySimplySealed(db, id)) return Http.Fail(409, Workflow.NeedsApproval);
            // Offen ist, wer noch nichts oder nur eine frühere Fassung erhalten hat.
            lock (Sending.GetOrAdd(id, _ => new object()))
            {
                var open = db.Query($"SELECT {Cols} FROM recipients WHERE release_id=$a AND (sent_at='' OR seal_id<>$b)", Read, id, CurrentSeal(db, id));
                var mailed = 0;
                try
                {
                    var links = Issue(db, cfg, ctx, mailer, id, u.Login(), open, "Verteilt", ref mailed);
                    return Results.Ok(new { sent = open.Count, mailed, links });
                }
                catch (MailFailed e) { return MailError(e); }
            }
        }).RequireAuthorization(Roles.Author);

        app.MapPost("/api/releases/{id:long}/remind", (long id, ClaimsPrincipal u, Db db, IConfiguration cfg, HttpContext ctx, Mailer mailer) =>
        {
            var r = ReleaseApi.Get(db, id);
            if (r is null) return Results.NotFound();
            if (r.Status != Statuses.Approved) return Http.Fail(409, "Erinnern geht nur bei einer gültigen, versiegelten Fassung.");
            lock (Sending.GetOrAdd(id, _ => new object()))
            {
                // Wer in der letzten Minute einen Link bekam, wird nicht nochmals erinnert (Doppelklick, zwei Personen zugleich):
                // Der neue Link machte den eben verschickten ungültig.
                var open = db.Query($"SELECT {Cols} FROM recipients WHERE release_id=$a AND sent_at<>'' AND ack_at='' AND seal_id=$b AND token_at<$c", Read,
                    id, CurrentSeal(db, id), AppClock.UtcNow.AddMinutes(-1).ToString("o"));
                var mailed = 0;
                try
                {
                    var links = Issue(db, cfg, ctx, mailer, id, u.Login(), open, "Erinnert", ref mailed);
                    return Results.Ok(new { sent = open.Count, mailed, links });
                }
                catch (MailFailed e) { return MailError(e); }
            }
        }).RequireAuthorization(Roles.Author);

        // Öffentliche Seite für Empfänger: nur mit gültigem persönlichem Link.
        app.MapGet("/api/public/recipient", (HttpContext ctx, DemoMode demo) =>
        {
            var db = demo.ForLink(real => ByToken(real, ctx) is not null);
            var p = ByToken(db, ctx);
            if (p is null) return Results.Unauthorized();
            if (p.OpenedAt.Length == 0)
                db.Write(tx =>
                {
                    tx.Exec("UPDATE recipients SET opened_at=$a WHERE id=$b AND opened_at=''", AppClock.UtcNow.ToString("o"), p.Id);
                    tx.Audit("Empfänger " + p.Email, "Release-Info geöffnet", $"Release #{p.ReleaseId}");
                    return 0;
                });
            // Der Link zeigt die Fassung, die verteilt wurde. Eine neuere sieht der Empfänger erst, wenn sie ihm geschickt wird:
            // So gehört die Kenntnisnahme immer zu dem, was er gelesen hat.
            var sent = db.Query("SELECT s.content FROM recipients r JOIN seals s ON s.id=r.seal_id AND s.release_id=r.release_id WHERE r.id=$a", x => x.GetString(0), p.Id).FirstOrDefault();
            var view = sent is not null ? AudienceView(Seal.Parse(sent), p.Audience) : AudienceView(db, p.ReleaseId, p.Audience);
            if (view is null) return Results.NotFound();
            var (from, to, _) = GoLiveApi.Window(db, p.ReleaseId);
            var live = LiveApi.Public(LiveApi.StateOf(db, p.ReleaseId), from.Length > 0 && to.Length > 0 ? $"{from} bis {to}" : "");
            return Results.Ok(new { p.Name, p.Audience, audienceLabel = Audiences[p.Audience], p.AckAt, p.Question, release = view.Head, items = view.Items, live });
        }).AllowAnonymous();

        app.MapPost("/api/public/recipient/ack", (HttpContext ctx, DemoMode demo) =>
        {
            var db = demo.ForLink(real => ByToken(real, ctx) is not null);
            var p = ByToken(db, ctx);
            if (p is null) return Results.Unauthorized();
            var ts = p.AckAt;
            if (ts.Length == 0)
            {
                ts = AppClock.UtcNow.ToString("o");
                db.Write(tx =>
                {
                    tx.Exec("UPDATE recipients SET ack_at=$a, opened_at=CASE WHEN opened_at='' THEN $a ELSE opened_at END WHERE id=$b", ts, p.Id);
                    tx.Audit("Empfänger " + p.Email, "Kenntnisnahme bestätigt", $"Release #{p.ReleaseId}, Empfänger #{p.Id} ({Audiences[p.Audience]})");
                    return 0;
                });
            }
            return Results.Ok(new { ackAt = ts });
        }).AllowAnonymous();

        app.MapPost("/api/public/recipient/question", (QuestionIn q, HttpContext ctx, DemoMode demo) =>
        {
            var db = demo.ForLink(real => ByToken(real, ctx) is not null);
            var p = ByToken(db, ctx);
            if (p is null) return Results.Unauthorized();
            var text = q.Text?.Trim() ?? "";
            if (text.Length == 0 || text.Length > Limits.Text) return Results.BadRequest("Frage fehlt oder ist zu lang");
            // Dieselbe Frage nochmals: nichts zu tun, keine weitere Audit-Zeile.
            if (db.Query("SELECT question FROM recipients WHERE id=$a", r => r.GetString(0), p.Id).FirstOrDefault() == text) return Results.Ok();
            if (!MayAsk(db.GetHashCode() + ":" + p.Id)) return Http.Fail(429, "Zu viele Fragen in kurzer Zeit. Bitte später nochmals versuchen oder direkt antworten.");
            db.Write(tx =>
            {
                tx.Exec("UPDATE recipients SET question=$a, question_at=$b WHERE id=$c", text, AppClock.UtcNow.ToString("o"), p.Id);
                tx.Audit("Empfänger " + p.Email, "Frage gestellt", $"Release #{p.ReleaseId}, Empfänger #{p.Id}");
                return 0;
            });
            return Results.Ok();
        }).AllowAnonymous();
    }
}
