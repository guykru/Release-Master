using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record TipPrefsIn(string? Mode, string? Mute, string? Unmute);
public sealed record CheckIn(long? EntryId, string? Text, bool Ai, bool DryRun);
public sealed record FieldsIn(long? EntryId, string? Title, string? Description, string? Tech, bool DryRun);
public sealed record ReleaseAssistIn(long ReleaseId, bool DryRun);
public sealed record NamesIn(string? Kind, string[]? Numbers, bool DryRun);
public sealed record PrefillIn(Dictionary<string, string?>? Fields, string? Heat);

/// <summary>
/// Tipps des Assistenten überall in der App und die KI-Hilfen, die sie anbieten. Tipps erkennt der Server nach festen Regeln,
/// ohne Sprachmodell. Eine KI-Hilfe läuft nur auf Klick, mit dem eigenen Schlüssel, und liefert nur Vorschläge. Im Audit steht,
/// wer wann welche Hilfe genutzt hat, mit Anzahl und Anbieter, nie der Inhalt.
/// </summary>
public static class TipsApi
{
    public const string Off = "Diese Hilfe des Assistenten ist ausgeschaltet. Ein Administrator kann sie unter Einstellungen › Assistent einschalten.";
    public const int MaxCheckText = 4000;

    /// <summary>KI-Hilfen, die diese Person gerade nutzen kann.</summary>
    private static HashSet<string> AiFor(Assistant a, long userId) => a.ReadyFor(userId) ? a.Helpers.ToHashSet() : [];

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/tips", (ClaimsPrincipal u, Db db, IConfiguration cfg, Assistant a) =>
        {
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            var (mode, muted) = TipPrefs.Get(db, me.Id);
            var tips = Tips.For(db, cfg, u, DateTime.Now, AiFor(a, me.Id)).Where(t => !muted.Contains(t.Kind)).ToList();
            return Results.Ok(new { mode, muted, kinds = Tips.Kinds.Select(k => new { kind = k.Kind, label = k.Label }), tips });
        });

        // Nur die eigenen Einstellungen. Ohne Audit: Sie ändern nichts an Releases und keine Rechte.
        app.MapPut("/api/tips/prefs", (TipPrefsIn input, ClaimsPrincipal u, Db db) =>
        {
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            if (input.Mode is { } m && !TipPrefs.Modes.Contains(m)) return Http.Fail(400, "Erlaubt sind an, wichtig oder aus.");
            foreach (var k in new[] { input.Mute, input.Unmute })
                if (k is not null && !Tips.Kinds.Any(x => x.Kind == k)) return Http.Fail(400, "Unbekannte Tipp-Art.");
            db.Write(tx =>
            {
                if (input.Mode is { } mode) TipPrefs.Set(tx, me.Id, "mode", mode);
                if (input.Mute is { } mute) TipPrefs.Set(tx, me.Id, "mute:" + mute, "1");
                if (input.Unmute is { } unmute) TipPrefs.Set(tx, me.Id, "mute:" + unmute, "0");
                return 0;
            });
            var (mo, mu) = TipPrefs.Get(db, me.Id);
            return Results.Ok(new { mode = mo, muted = mu });
        });

        // Pflichtfelder vorfüllen: aus Heat, Applikationsliste und früheren Einträgen, ohne Sprachmodell. Nur Vorschläge
        // für leere Felder; die Oberfläche füllt damit das Formular, gespeichert wird wie immer.
        app.MapPost("/api/entries/{id:long}/prefill", (long id, PrefillIn input, Db db) =>
        {
            if (db.Query("SELECT release_id FROM entries WHERE id=$a", r => r.GetInt64(0), id).FirstOrDefault() is not (> 0 and var rid)) return Results.NotFound();
            var fields = (input.Fields ?? []).Where(x => x.Key.Length <= 40).ToDictionary(x => x.Key, x => x.Value ?? "");
            return Results.Ok(new { proposals = Prefill.ForEntry(db, id, rid, fields, input.Heat) });
        }).RequireAuthorization(Roles.Author);

        // Vorschlag für ein neues Release: Name und Datum nach Regeln.
        app.MapGet("/api/releases/prefill", (string? customer, Db db, IConfiguration cfg) =>
        {
            var (name, planned, why) = Prefill.ForRelease(db, cfg, (customer ?? "").Trim(), DateOnly.FromDateTime(DateTime.Now));
            return Results.Ok(new { name, planned, why });
        }).RequireAuthorization(Roles.Author);

        // Text prüfen: Regeln immer (auf diesem Server), dazu auf Wunsch der Assistent für Fachjargon und interne Namen.
        // Der Text kommt aus dem Formular, auch wenn er noch nicht gespeichert ist; gesendet wird er nur maskiert.
        app.MapPost("/api/assist/check", async (CheckIn input, ClaimsPrincipal u, Db db, Assistant a, CancellationToken ct) =>
        {
            var text = (input.Text ?? "").Trim();
            if (text.Length == 0) return Results.Ok(new { issues = Array.Empty<TextIssue>() });
            if (text.Length > MaxCheckText) return Http.Fail(400, $"Der Text ist zu lang (höchstens {MaxCheckText} Zeichen).");
            var people = db.Query("SELECT login, display FROM users", r => new[] { r.GetString(0), r.GetString(1) }).SelectMany(x => x)
                .Concat(db.Query("SELECT DISTINCT owner FROM entries WHERE owner<>''", r => r.GetString(0))).ToList();
            var rules = AiHelp.CheckRules(text, people);
            if (!input.Ai) return Results.Ok(new { issues = rules });
            if (!a.Helpers.Contains(AiHelp.Check)) return Http.Fail(403, Off);
            var masker = AiHelp.MaskerFor(db);
            var masked = masker.Mask(text);
            var (system, user) = AiHelp.CheckPrompt(masked);
            if (input.DryRun) return Results.Ok(new { request = user, provider = a.Provider, local = a.Local });
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            try
            {
                var ai = AiHelp.ParseCheck(await a.Complete(system, user, me.Id, 1500, ct), masked)
                    .Where(i => !rules.Any(r => r.Text.Equals(i.Text, StringComparison.OrdinalIgnoreCase)) && !i.Text.StartsWith("Person ", StringComparison.Ordinal)).ToList();
                db.Write(tx => { tx.Audit(u.Login(), "Assistent genutzt",
                    $"Text prüfen{(input.EntryId is { } id ? ", Eintrag " + id : "")}: {text.Length} Zeichen, {masker.Count} Stellen maskiert, {ai.Count} Funde, {a.Provider}, {a.Model}"); return 0; });
                return Results.Ok(new { issues = rules.Concat(ai) });
            }
            catch (AssistantException x) { return Http.Fail(503, x.Message); }
        }).RequireAuthorization(Roles.Author);

        // Kategorie, Auswirkung und Unterbruch vorschlagen: nur Titel, Beschreibung und technische Details, maskiert.
        app.MapPost("/api/assist/fields", async (FieldsIn input, ClaimsPrincipal u, Db db, Assistant a, CancellationToken ct) =>
        {
            if (!a.Helpers.Contains(AiHelp.Fields)) return Http.Fail(403, Off);
            if (string.IsNullOrWhiteSpace(input.Title) && string.IsNullOrWhiteSpace(input.Description) && string.IsNullOrWhiteSpace(input.Tech))
                return Http.Fail(400, "Zuerst Titel oder Beschreibung erfassen.");
            var masker = AiHelp.MaskerFor(db);
            var (system, user) = AiHelp.FieldsPrompt(masker.Mask(AiHelp.CutField(input.Title)), masker.Mask(AiHelp.CutField(input.Description)), masker.Mask(AiHelp.CutField(input.Tech)));
            if (input.DryRun) return Results.Ok(new { request = user, provider = a.Provider, local = a.Local });
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            try
            {
                var hint = AiHelp.ParseFields(await a.Complete(system, user, me.Id, 600, ct));
                db.Write(tx => { tx.Audit(u.Login(), "Assistent genutzt",
                    $"Felder vorschlagen{(input.EntryId is { } id ? ", Eintrag " + id : "")}: {masker.Count} Stellen maskiert, {(hint is null ? "kein Vorschlag" : "Vorschlag")}, {a.Provider}, {a.Model}"); return 0; });
                return Results.Ok(new { hint });
            }
            catch (AssistantException x) { return Http.Fail(503, x.Message); }
        }).RequireAuthorization(Roles.Author);

        // Heat-Changes ohne Release, die zum Release passen: Nummer, Titel und Kurzbeschreibung (maskiert), dazu die
        // Applikationen des Releases. Anhängen geht danach über die gewohnte Schnittstelle der Heat-Liste.
        app.MapPost("/api/assist/heat", async (ReleaseAssistIn input, ClaimsPrincipal u, Db db, Assistant a, CancellationToken ct) =>
        {
            if (!a.Helpers.Contains(AiHelp.Heat)) return Http.Fail(403, Off);
            if (ReleaseApi.Get(db, input.ReleaseId) is not { } r) return Results.NotFound();
            var used = db.Query("SELECT reference FROM entries WHERE reference<>''", x => x.GetString(0)).SelectMany(HeatSettings.Numbers).ToHashSet();
            var masker = AiHelp.MaskerFor(db);
            // Nur Tickets des Release-Kunden (und solche ohne erkennbaren Kunden) kommen in die Anfrage.
            var cards = Customers.All(db); var card = Customers.Find(db, r.Customer); var allApps = Apps.All(db);
            var changes = db.Query("SELECT number, subject, extra FROM heat_changes ORDER BY fetched_at DESC, number DESC",
                    x => (Number: x.GetString(0), Subject: x.GetString(1), Extra: x.GetString(2)))
                .Where(c => !used.Contains(c.Number))
                .Where(c => CustomerView.Fit(r.Customer, card, CustomerView.CustomerOf(cards, allApps, ParseExtra(c.Extra), c.Subject)) != CustomerFit.Other)
                .Take(AiHelp.MaxChanges)
                .Select(c => (c.Number, masker.Mask(Short(c.Subject, 200)), masker.Mask(Short(HeatChangesApi.Pick(ParseExtra(c.Extra), ["description", "beschreibung", "details"]), 240))))
                .ToList();
            if (changes.Count == 0) return Results.Ok(new { hints = Array.Empty<HeatHint>(), nothing = true });
            var apps = db.Query("SELECT a.name FROM release_apps ra JOIN applications a ON a.id=ra.app_id WHERE ra.release_id=$a ORDER BY a.name", x => x.GetString(0), r.Id);
            var (system, user) = AiHelp.HeatPrompt(r.Name, r.Customer, apps, changes);
            if (input.DryRun) return Results.Ok(new { request = user, provider = a.Provider, local = a.Local });
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            try
            {
                var hints = AiHelp.ParseHeat(await a.Complete(system, user, me.Id, 2000, ct), changes);
                db.Write(tx => { tx.Audit(u.Login(), "Assistent genutzt",
                    $"Heat-Changes zum Release #{r.Id}: {changes.Count} Changes, {apps.Count} Applikationen, {hints.Count} Vorschläge, {a.Provider}, {a.Model}"); return 0; });
                return Results.Ok(new { hints });
            }
            catch (AssistantException x) { return Http.Fail(503, x.Message); }
        }).RequireAuthorization(Roles.Author);

        // Kurznamen für Heat-Tickets: nur Nummer und Betreff, maskiert. Gespeichert wird erst, wenn die Person übernimmt.
        app.MapPost("/api/assist/heat-names", async (NamesIn input, ClaimsPrincipal u, Db db, Assistant a, CancellationToken ct) =>
        {
            if (!a.Helpers.Contains(AiHelp.Names)) return Http.Fail(403, Off);
            var kind = input.Kind is "incidents" or "problems" ? input.Kind : "changes";
            var wanted = (input.Numbers ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct().Take(AiHelp.MaxNames).ToHashSet();
            if (wanted.Count == 0) return Http.Fail(400, "Bitte mindestens ein Ticket wählen.");
            var masker = AiHelp.MaskerFor(db);
            var tickets = HeatNames.Load(db, kind).Values.Where(t => wanted.Contains(t.Number))
                .Select(t => (t.Number, masker.Mask(Short(t.Subject, 300)))).ToList();
            if (tickets.Count == 0) return Http.Fail(404, "Die gewählten Tickets sind nicht gespeichert.");
            var (system, user) = AiHelp.NamesPrompt(tickets);
            if (input.DryRun) return Results.Ok(new { request = user, provider = a.Provider, local = a.Local });
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            try
            {
                var hints = AiHelp.ParseNames(await a.Complete(system, user, me.Id, 2000, ct), tickets);
                db.Write(tx => { tx.Audit(u.Login(), "Assistent genutzt",
                    $"Kurznamen für {tickets.Count} Heat-{(kind == "incidents" ? "Incidents" : kind == "problems" ? "Problems" : "Changes")}: {hints.Count} Vorschläge, {a.Provider}, {a.Model}"); return 0; });
                return Results.Ok(new { hints });
            }
            catch (AssistantException x) { return Http.Fail(503, x.Message); }
        }).RequireAuthorization(Roles.Author);

        // Zusammenfassung: nur die Fachtexte (sonst Beschreibung) mit Kategorie und Titel, maskiert. Nichts wird gespeichert.
        app.MapPost("/api/assist/summary", async (ReleaseAssistIn input, ClaimsPrincipal u, Db db, Assistant a, CancellationToken ct) =>
        {
            if (!a.Helpers.Contains(AiHelp.Summary)) return Http.Fail(403, Off);
            if (!u.IsInRole(Roles.Author) && !u.IsInRole(Roles.Approver)) return Results.Forbid();
            if (ReleaseApi.Get(db, input.ReleaseId) is not { } r) return Results.NotFound();
            var entries = ReleaseApi.Entries(db, r.Id);
            if (entries.Count == 0) return Http.Fail(400, "Das Release hat noch keine Einträge.");
            var masker = AiHelp.MaskerFor(db);
            var items = entries.Take(AiHelp.MaxEntries).Select(e => (e.Category, masker.Mask(Short(e.Title, 200)),
                masker.Mask(Short(e.TextBusiness.Trim().Length > 0 ? e.TextBusiness : e.Description, 600)))).ToList();
            var (system, user) = AiHelp.SummaryPrompt(r.Name, r.Customer, r.Planned, items);
            if (input.DryRun) return Results.Ok(new { request = user, provider = a.Provider, local = a.Local });
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            try
            {
                var text = (await a.Complete(system, user, me.Id, 800, ct)).Replace("ß", "ss").Trim();
                db.Write(tx => { tx.Audit(u.Login(), "Assistent genutzt",
                    $"Zusammenfassung Release #{r.Id}: {items.Count} Einträge, {masker.Count} Stellen maskiert, {a.Provider}, {a.Model}"); return 0; });
                return Results.Ok(new { text });
            }
            catch (AssistantException x) { return Http.Fail(503, x.Message); }
        });
    }

    private static string Short(string s, int max) { s = System.Text.RegularExpressions.Regex.Replace(s ?? "", @"\s+", " ").Trim(); return s.Length > max ? s[..max] + " …" : s; }

    private static Dictionary<string, string> ParseExtra(string json)
    {
        try { return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []; }
        catch (System.Text.Json.JsonException) { return []; }
    }
}
