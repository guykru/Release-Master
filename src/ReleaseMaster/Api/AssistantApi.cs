using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

/// <summary>Zielgruppe und, auf Wunsch, Werte aus dem Formular, die noch nicht gespeichert sind (z. B. nach dem Vorfüllen).</summary>
public sealed record SuggestIn(string? Audience, string? Title = null, string? Description = null, string? TextTech = null);
public sealed record MyKeyIn(string? Key);

public static class AssistantApi
{
    public const int MaxKeyLength = 400;

    public static void Map(WebApplication app)
    {
        // Stand für die angemeldete Person: Einrichtung und eigener Schlüssel, nie der Schlüssel selbst.
        app.MapGet("/api/assistant", (ClaimsPrincipal u, Db db, Assistant a) =>
        {
            var me = Users.Find(db, u.Login());
            var key = me is null ? "fehlt" : a.KeyState(me.Id);
            return new
            {
                configured = a.Configured && key is "ok" or "nicht nötig",
                setup = a.Configured, provider = a.Provider, model = a.Model, local = a.Local, key, import = a.ImportAllowed, helpers = a.Helpers,
            };
        });

        MapImport(app);

        app.MapPost("/api/entries/{id:long}/suggest", async (long id, SuggestIn input, ClaimsPrincipal u, Db db, Assistant a, CancellationToken ct) =>
        {
            if (input.Audience is not ("fach" or "mgmt")) return Results.BadRequest("Zielgruppe muss fach oder mgmt sein");
            if (!a.Helpers.Contains(AiHelp.Text)) return Http.Fail(403, TipsApi.Off);
            var e = db.Query($"SELECT {Entry.Columns} FROM entries WHERE id=$a", Entry.Read, id).FirstOrDefault();
            if (e is null) return Results.NotFound();
            static string Lim(string v) => v.Length > Limits.Text ? v[..Limits.Text] : v;
            e = e with { Title = input.Title is { } t ? Lim(t) : e.Title, Description = input.Description is { } d ? Lim(d) : e.Description, TextTech = input.TextTech is { } tt ? Lim(tt) : e.TextTech };
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            try
            {
                var masker = AiHelp.MaskerFor(db);
                var text = await a.Suggest(e, input.Audience, me.Id, ct, masker);
                // Wer wann über welchen Anbieter einen Vorschlag geholt hat. Ohne Inhalt und ohne Schlüssel.
                db.Write(tx => { tx.Audit(u.Login(), "Assistent genutzt", $"Eintrag {id}, {(input.Audience == "fach" ? "Fachtext" : "Management-Text")}, {masker.Count} Stellen maskiert, {a.Provider}, {a.Model}"); return 0; });
                return Results.Ok(new { text });
            }
            catch (AssistantException x) { return Http.Fail(503, x.Message); }
        }).RequireAuthorization(Roles.Author);

        // ---------- Eigener Schlüssel ----------
        // Nur für das eigene Konto. Es gibt bewusst keinen Weg, den Schlüssel einer anderen Person zu setzen, zu lesen,
        // zu prüfen oder zu löschen, auch nicht für Administratoren.
        app.MapPut("/api/assistant/my-key", (MyKeyIn input, ClaimsPrincipal u, Db db, Assistant a) =>
        {
            if (a.Local) return Http.Fail(400, "Der Assistent läuft lokal und braucht keinen Schlüssel.");
            var key = input.Key?.Trim() ?? "";
            if (key.Length < 20 || key.Length > MaxKeyLength || key.Any(char.IsWhiteSpace))
                return Http.Fail(400, "Das sieht nicht nach einem API-Schlüssel aus. Bitte den ganzen Schlüssel ohne Leerzeichen einfügen.");
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            db.Write(tx => { a.SetKey(tx, me.Id, key); tx.Audit(u.Login(), "Eigenen KI-Schlüssel hinterlegt", a.Provider); return 0; });
            return Results.Ok(new { key = a.KeyState(me.Id) });
        });

        app.MapDelete("/api/assistant/my-key", (ClaimsPrincipal u, Db db) =>
        {
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            db.Write(tx => { Assistant.DeleteKey(tx, me.Id); tx.Audit(u.Login(), "Eigenen KI-Schlüssel gelöscht", ""); return 0; });
            return Results.Ok();
        });

        app.MapPost("/api/assistant/test", async (ClaimsPrincipal u, Db db, Assistant a, CancellationToken ct) =>
        {
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            try { await a.Test(me.Id, ct); return Results.Ok(new { ok = true }); }
            catch (AssistantException x) { return Http.Fail(503, x.Message); }
        });
    }

    private static string Cut(string? s) => s is null ? "" : s.Length > 200 ? s[..200] : s;

    /// <summary>Hilfe beim Import der Applikationsliste. Nichts wird hier gespeichert: Vorschläge gehen zurück in die
    /// Oberfläche und wirken erst mit «Übernehmen» auf die gelesene Tabelle. Gespeichert wird wie bisher im letzten Schritt.</summary>
    private static void MapImport(WebApplication app)
    {
        var limit = new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(AdminApi.ImportMaxBytes);
        const string Off = "Der Assistent beim Import ist ausgeschaltet. Ein Administrator kann ihn unter Einstellungen › Assistent einschalten.";

        // Spalten zuordnen: Spaltenköpfe und höchstens fünf maskierte Beispielzeilen. Mit dryRun nur zeigen, was gesendet würde.
        app.MapPost("/api/apps/import/assist/columns", async (AssistColumnsIn input, ClaimsPrincipal u, Db db, Assistant a, CancellationToken ct) =>
        {
            if (!a.ImportAllowed) return Http.Fail(403, Off);
            var header = input.Header ?? [];
            if (header.Length == 0 || header.Length > 300) return Http.Fail(400, "Die Tabelle hat keine Spalten.");
            var samples = input.Samples ? ImportAssist.Samples(header, input.Rows ?? []) : [];
            var (system, user) = ImportAssist.ColumnsPrompt(Cut(input.Table), header, samples);
            if (input.DryRun) return Results.Ok(new { request = user, provider = a.Provider, local = a.Local });
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            try
            {
                var hints = ImportAssist.ParseColumns(await a.Complete(system, user, me.Id, 4000, ct), header.Length);
                db.Write(tx => { tx.Audit(u.Login(), "Assistent genutzt",
                    $"Import, Spalten zuordnen: {header.Length} Spalten, {(samples.Count > 0 ? samples.Count + " Beispielzeilen maskiert" : "ohne Beispielzeilen")}, {a.Provider}, {a.Model}"); return 0; });
                return Results.Ok(new { hints });
            }
            catch (AssistantException x) { return Http.Fail(503, x.Message); }
        }).WithMetadata(limit).RequireAuthorization(Roles.Author);

        // Bereinigen nach festen Regeln: läuft nur auf diesem Server, ohne Assistent.
        app.MapPost("/api/apps/import/assist/clean", (AssistCleanIn input, Db db) =>
        {
            try
            {
                return Results.Ok(new { hints = ImportAssist.Rules(input.Header ?? [], input.Rows ?? [], input.Lines ?? [], input.Mapping ?? [],
                    input.DefaultCustomer ?? "", Apps.All(db)) });
            }
            catch (ImportException e) { return Results.BadRequest(e.Message); }
        }).WithMetadata(limit).RequireAuthorization(Roles.Author);

        // Abgleich mit dem Assistenten: nur Applikationsnamen (aus der Datei und bereits erfasste) und unbekannte Werte.
        app.MapPost("/api/apps/import/assist/clean-ai", async (AssistCleanIn input, ClaimsPrincipal u, Db db, Assistant a, CancellationToken ct) =>
        {
            if (!a.ImportAllowed) return Http.Fail(403, Off);
            var mapping = input.Mapping ?? [];
            if (mapping.Length != (input.Header ?? []).Length) return Http.Fail(400, "Die Zuordnung passt nicht zu den Spalten der Tabelle.");
            var ask = ImportAssist.AskFor(input.Rows ?? [], mapping, input.DefaultCustomer ?? "", Apps.All(db));
            if (ImportAssist.Empty(ask)) return Results.Ok(new { hints = Array.Empty<CleanHint>(), request = "", nothing = true });
            var (system, user) = ImportAssist.CleanPrompt(ask);
            if (input.DryRun) return Results.Ok(new { request = user, provider = a.Provider, local = a.Local });
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            try
            {
                var hints = ImportAssist.ParseClean(await a.Complete(system, user, me.Id, 8000, ct), ask, mapping);
                db.Write(tx => { tx.Audit(u.Login(), "Assistent genutzt",
                    $"Import, Daten bereinigen: {ask.Names.Count} Namen, {ask.Known.Count} erfasste Namen, {ask.Criticality.Count + ask.Status.Count} unbekannte Werte, {a.Provider}, {a.Model}"); return 0; });
                return Results.Ok(new { hints });
            }
            catch (AssistantException x) { return Http.Fail(503, x.Message); }
        }).WithMetadata(limit).RequireAuthorization(Roles.Author);
    }
}
