using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record DemoIn(string? Confirm);

/// <summary>Einstellungen › Demo-Modus: ein- und ausschalten, zurücksetzen, Nachimport vorführen, Beispieldateien herunterladen.</summary>
public static class DemoApi
{
    /// <summary>Wer schaltet, tippt dieses Wort ab: ein Versehen soll nicht alle Benutzer in die Demo schicken.</summary>
    public const string Word = "DEMO";

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/demo", (DemoMode demo) =>
        {
            var started = demo.Started();
            var summary = demo.Active ? DemoSeed.Summary(demo.Current) : null;
            return new
            {
                active = demo.Active, since = started?.Since ?? "", by = started?.By ?? "", word = Word,
                files = DemoSeed.Files.Select(f => new { name = f.Label, content = f.Content, target = f.Target }),
                people = DemoSeed.People.Select(p => new { p.Display, p.Roles }),
                summary, secondStand = summary?.SecondStand ?? false,
            };
        }).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/demo/start", (DemoIn input, ClaimsPrincipal u, DemoMode demo) =>
        {
            if (!Confirmed(input)) return Http.Fail(400, $"Zur Bestätigung «{Word}» eintippen.");
            if (demo.Active) return Http.Fail(409, "Der Demo-Modus ist schon eingeschaltet.");
            try { return Results.Ok(new { active = true, summary = demo.Start(u.Login()) }); }
            catch (Exception e) when (Failed(e)) { return Http.Fail(500, "Die Demo-Daten liessen sich nicht anlegen: " + e.Message); }
        }).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/demo/stop", (DemoIn input, ClaimsPrincipal u, DemoMode demo, IConfiguration cfg, AuthState state) =>
        {
            if (!RealAdmin(demo, u, cfg, state)) return Http.Fail(403, OnlyRealAdmin);
            if (!Confirmed(input)) return Http.Fail(400, $"Zur Bestätigung «{Word}» eintippen.");
            if (!demo.Active) return Http.Fail(409, "Der Demo-Modus ist nicht eingeschaltet.");
            demo.Stop(u.Login());
            return Results.Ok(new { active = false });
        }).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/demo/reset", (DemoIn input, ClaimsPrincipal u, DemoMode demo, IConfiguration cfg, AuthState state) =>
        {
            if (!RealAdmin(demo, u, cfg, state)) return Http.Fail(403, OnlyRealAdmin);
            if (!Confirmed(input)) return Http.Fail(400, $"Zur Bestätigung «{Word}» eintippen.");
            if (!demo.Active) return Http.Fail(409, "Der Demo-Modus ist nicht eingeschaltet.");
            try { return Results.Ok(new { active = true, summary = demo.Reset(u.Login()) }); }
            catch (Exception e) when (Failed(e)) { return Http.Fail(500, "Die Demo-Daten liessen sich nicht neu aufbauen: " + e.Message); }
        }).RequireAuthorization(Roles.Admin);

        // Change-Export Stand 2 einspielen: zeigt den Abgleich (neue, geänderte, fehlende Changes) wie beim echten Nachimport.
        app.MapPost("/api/demo/second-stand", (ClaimsPrincipal u, DemoMode demo) =>
        {
            if (!demo.Active) return Http.Fail(409, "Nur im Demo-Modus.");
            if (DemoSeed.Summary(demo.Current).SecondStand) return Http.Fail(409, "Stand 2 ist schon eingespielt. «Demo-Daten zurücksetzen» beginnt wieder bei Stand 1.");
            var (count, changed, removed) = DemoSeed.SecondStand(demo.Current, u.Login());
            return Results.Ok(new { count, changed, removed });
        }).RequireAuthorization(Roles.Admin);

        // Die sieben Beispieldateien zum Ausprobieren der Importe von Hand, in der Demo oder auf einem Testsystem.
        app.MapGet("/api/demo/testdaten.zip", () => Results.File(DemoSeed.Zip(), "application/zip", "ReleaseMaster-Testdaten.zip"))
            .RequireAuthorization(Roles.Admin);
    }

    private const string OnlyRealAdmin = "Den Demo-Modus beenden oder zurücksetzen darf nur, wer auch ausserhalb der Demo Administrator ist.";

    /// <summary>Beenden und Zurücksetzen schreiben in den echten Audit-Trail. Darum zählt die Rolle in der echten Datenbank:
    /// Ein Konto, das nur in der Demo angelegt oder dort zum Administrator gemacht wurde, genügt nicht.</summary>
    private static bool RealAdmin(DemoMode demo, ClaimsPrincipal u, IConfiguration cfg, AuthState state)
    {
        if (Users.Find(demo.Real, u.Login()) is not { Active: true } user) return false;
        if (Roles.Parse(user.Roles).Contains(Roles.Admin)) return true;
        // Bei Windows-Anmeldung bleibt die AD-Gruppe die Quelle für die Administratorrolle (wie im RoleLoader).
        return state.Mode == AuthModes.Windows && cfg["Auth:AdminGroup"] is { Length: > 0 } g && u.IsInRole(g);
    }

    private static bool Failed(Exception e) =>
        e is ImportException or InvalidOperationException or IOException or UnauthorizedAccessException or System.Data.Common.DbException;

    private static bool Confirmed(DemoIn? input) => string.Equals((input?.Confirm ?? "").Trim(), Word, StringComparison.OrdinalIgnoreCase);
}
