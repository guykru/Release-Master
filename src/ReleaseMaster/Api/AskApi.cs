using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record NotesIn(long ReleaseId, string? Audience, bool DryRun);
public sealed record AskTurn(string? Q, string? A);
public sealed record AskIn(long ReleaseId, string? Question, AskTurn[]? History, bool DryRun);
public sealed record TextsIn(string? Business, string? Mgmt);

/// <summary>KI-Hilfen für das ganze Release: Release Notes für drei Leser, fehlende Fachtexte, «Frag das Release».
/// Jede Hilfe läuft mit dem eigenen Firmen-Schlüssel der Person; im Audit steht nur, dass sie genutzt wurde.</summary>
public static class AskApi
{
    private const string Off = "Diese Hilfe hat der Administrator ausgeschaltet.";

    private static List<string> People(Db db) => db.Query("SELECT login, display FROM users", r => new[] { r.GetString(0), r.GetString(1) }).SelectMany(x => x)
        .Concat(db.Query("SELECT DISTINCT owner FROM entries WHERE owner<>''", r => r.GetString(0))).ToList();

    private static void Used(Db db, ClaimsPrincipal u, Assistant a, string what, AiHelp.Masker m) =>
        db.Write(tx => { tx.Audit(u.Login(), "Assistent genutzt", $"{what}, {m.Count} Stellen maskiert, {a.Provider}, {a.Model}"); return 0; });

    private static string Cut(string? s, int max) { s = (s ?? "").Trim(); return s.Length > max ? s[..max] : s; }

    public static void Map(WebApplication app)
    {
        app.MapPost("/api/assist/notes", async (NotesIn input, ClaimsPrincipal u, Db db, Assistant a, CancellationToken ct) =>
        {
            if (!a.Helpers.Contains(AiHelp.Notes)) return Http.Fail(403, Off);
            if (!u.IsInRole(Roles.Author) && !u.IsInRole(Roles.Approver)) return Results.Forbid();
            var audience = input.Audience ?? "";
            if (!AiRelease.Audiences.ContainsKey(audience)) return Results.BadRequest("Leserkreis muss kunde, it oder gl sein");
            if (ReleaseApi.Get(db, input.ReleaseId) is not { } r) return Results.NotFound();
            var entries = ReleaseApi.Entries(db, r.Id);
            if (entries.Count == 0) return Http.Fail(400, "Das Release hat noch keine Einträge.");
            var masker = AiHelp.MaskerFor(db);
            var (system, user) = AiRelease.NotesPrompt(audience, r, entries, masker);
            if (input.DryRun) return Results.Ok(new { request = user, provider = a.Provider, local = a.Local });
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            try
            {
                var answer = await a.Complete(system, user, me.Id, 1200, ct);
                Used(db, u, a, $"Release Notes «{AiRelease.Audiences[audience].Label}» Release #{r.Id}: {entries.Count} Einträge", masker);
                return AiRelease.ParseNotes(answer, audience, entries, People(db)) is { } d ? Results.Ok(d)
                    : Http.Fail(502, "Der Assistent hat keinen brauchbaren Entwurf geliefert. Bitte nochmals versuchen.");
            }
            catch (AssistantException x) { return Http.Fail(503, x.Message); }
        });

        app.MapPost("/api/assist/texts", async (ReleaseAssistIn input, ClaimsPrincipal u, Db db, Assistant a, CancellationToken ct) =>
        {
            if (!a.Helpers.Contains(AiHelp.Notes)) return Http.Fail(403, Off);
            if (!u.IsInRole(Roles.Author)) return Results.Forbid();
            if (ReleaseApi.Get(db, input.ReleaseId) is not { } r) return Results.NotFound();
            var missing = AiRelease.MissingTexts(ReleaseApi.Entries(db, r.Id));
            if (missing.Count == 0) return Results.Ok(new { drafts = Array.Empty<TextDraft>(), nothing = true });
            var masker = AiHelp.MaskerFor(db);
            var (system, user) = AiRelease.TextsPrompt(missing, masker);
            if (input.DryRun) return Results.Ok(new { request = user, provider = a.Provider, local = a.Local });
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            try
            {
                var answer = await a.Complete(system, user, me.Id, 3000, ct);
                Used(db, u, a, $"Fachtexte Release #{r.Id}: {missing.Count} Einträge", masker);
                return Results.Ok(new { drafts = AiRelease.ParseTexts(answer, missing, People(db)) });
            }
            catch (AssistantException x) { return Http.Fail(503, x.Message); }
        });

        // Übernimmt Texte aus dem Vorschlag, aber nur in Felder, die noch leer sind. Wie Speichern im Formular: neue Revision, Audit.
        app.MapPost("/api/entries/{id:long}/texts", (long id, TextsIn input, ClaimsPrincipal u, Db db, Notifier notifier, IConfiguration cfg, HttpContext ctx) =>
        {
            var user = u.Login();
            var business = (input.Business ?? "").Trim();
            var mgmt = (input.Mgmt ?? "").Trim();
            if (business.Length > Limits.Text || mgmt.Length > Limits.Text) return Results.BadRequest($"Text ist länger als {Limits.Text} Zeichen");
            if (business.Length + mgmt.Length == 0) return Results.BadRequest("Kein Text");
            var reopened = false;
            var result = db.Write(tx =>
            {
                var e = tx.Read($"SELECT {Entry.Columns} FROM entries WHERE id=$a", Entry.Read, id).FirstOrDefault();
                if (e is null) return Results.NotFound();
                if (e.LockedFor(user, AppClock.UtcNow)) return Http.Fail(423, $"{e.LockedBy} bearbeitet den Eintrag gerade.");
                if (tx.Scalar("SELECT archived_at FROM releases WHERE id=$a", e.ReleaseId) is not "") return Http.Fail(409, "Das Release ist archiviert.");
                var setB = business.Length > 0 && e.TextBusiness.Trim().Length == 0;
                var setM = mgmt.Length > 0 && e.TextMgmt.Trim().Length == 0;
                if (!setB && !setM) return Results.Ok(new { rev = e.Rev, filled = false });
                tx.Exec("UPDATE entries SET text_business=$a, text_mgmt=$b, rev=rev+1, status=CASE WHEN status=$c THEN $d ELSE status END WHERE id=$e",
                    setB ? business : e.TextBusiness, setM ? mgmt : e.TextMgmt, Statuses.Approved, Statuses.Review, id);
                tx.InsertIgnore("authors", ["release_id", "entry_id", "user"], ["release_id", "entry_id", "user"], e.ReleaseId, id, user);
                EntryApi.Snapshot(tx, id, user);
                EntryApi.Reopen(tx, e.ReleaseId, user);
                tx.Audit(user, "Eintrag geändert", $"Eintrag #{id}, Revision {e.Rev + 1}, Text aus Vorschlag des Assistenten übernommen: "
                    + string.Join(", ", new[] { setB ? "Fachbereich" : null, setM ? "Management" : null }.OfType<string>())
                    + (e.Status == Statuses.Approved ? $", Freigabe aufgehoben: {Statuses.Approved} → {Statuses.Review}" : ""));
                reopened = e.Status == Statuses.Approved;
                return Results.Ok(new { rev = e.Rev + 1, filled = true });
            });
            if (reopened) EntryApi.ReviewAgain(notifier, db, cfg, ctx, u, [id]);
            return result;
        }).RequireAuthorization(Roles.Author);

        app.MapPost("/api/assist/ask", async (AskIn input, ClaimsPrincipal u, Db db, IConfiguration cfg, Assistant a, CancellationToken ct) =>
        {
            if (!a.Helpers.Contains(AiHelp.Ask)) return Http.Fail(403, Off);
            var question = (input.Question ?? "").Trim();
            if (question.Length == 0) return Results.BadRequest("Bitte eine Frage eingeben.");
            if (question.Length > AiRelease.MaxQuestion) return Results.BadRequest($"Die Frage ist länger als {AiRelease.MaxQuestion} Zeichen.");
            if (ReleaseApi.Get(db, input.ReleaseId) is not { } r) return Results.NotFound();
            var entries = ReleaseApi.Entries(db, r.Id);
            var masker = AiHelp.MaskerFor(db);
            var context = AiRelease.Context(db, cfg, r, entries, u, masker);
            // Der Verlauf kommt aus dem Browser: gekürzt und erneut maskiert.
            var history = (input.History ?? []).TakeLast(AiRelease.MaxTurns)
                .Select(h => (masker.Mask(Cut(h.Q, 600)), masker.Mask(Cut(h.A, 600)))).ToList();
            var today = AppClock.Today;
            var (system, user) = AiRelease.AskPrompt(context, history, masker.Mask(question), today.ToString("yyyy-MM-dd"));
            if (input.DryRun) return Results.Ok(new { request = user, provider = a.Provider, local = a.Local });
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            try
            {
                var answer = await a.Complete(system, user, me.Id, 900, ct);
                Used(db, u, a, $"Frage an Release #{r.Id}: {question.Length} Zeichen, {entries.Count} Einträge im Kontext", masker);
                return AiRelease.ParseAsk(answer, r, entries, u, today, masker, CockpitApi.Freezes(db, r.Customer)) is { } res ? Results.Ok(res)
                    : Http.Fail(502, "Der Assistent hat keine brauchbare Antwort geliefert. Bitte anders fragen.");
            }
            catch (AssistantException x) { return Http.Fail(503, x.Message); }
        }).RequireAuthorization(AuthSetup.WorkPolicy);
    }
}
