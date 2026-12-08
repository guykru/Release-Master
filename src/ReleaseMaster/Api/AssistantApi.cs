using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record SuggestIn(string? Audience);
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
                setup = a.Configured, provider = a.Provider, model = a.Model, local = a.Local, key,
            };
        });

        app.MapPost("/api/entries/{id:long}/suggest", async (long id, SuggestIn input, ClaimsPrincipal u, Db db, Assistant a, CancellationToken ct) =>
        {
            if (input.Audience is not ("fach" or "mgmt")) return Results.BadRequest("Zielgruppe muss fach oder mgmt sein");
            var e = db.Query($"SELECT {Entry.Columns} FROM entries WHERE id=$a", Entry.Read, id).FirstOrDefault();
            if (e is null) return Results.NotFound();
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            try
            {
                var text = await a.Suggest(e, input.Audience, me.Id, ct);
                // Wer wann über welchen Anbieter einen Vorschlag geholt hat. Ohne Inhalt und ohne Schlüssel.
                if (!a.Local) db.Write(tx => { tx.Audit(u.Login(), "Assistent genutzt", $"Eintrag {id}, {a.Provider}, {a.Model}"); return 0; });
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
}
