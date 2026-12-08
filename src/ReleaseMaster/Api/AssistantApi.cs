using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record SuggestIn(string? Audience);

public static class AssistantApi
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/assistant", (Assistant a) => new { configured = a.Configured });

        app.MapPost("/api/entries/{id:long}/suggest", async (long id, SuggestIn input, Db db, Assistant a, CancellationToken ct) =>
        {
            if (input.Audience is not ("fach" or "mgmt")) return Results.BadRequest("Zielgruppe muss fach oder mgmt sein");
            var e = db.Query($"SELECT {Entry.Columns} FROM entries WHERE id=$a", Entry.Read, id).FirstOrDefault();
            if (e is null) return Results.NotFound();
            try { return Results.Ok(new { text = await a.Suggest(e, input.Audience, ct) }); }
            catch (AssistantException x) { return Http.Fail(503, x.Message); }
        }).RequireAuthorization(Roles.Author);
    }
}
