using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

/// <summary>
/// «Erste Schritte» auf «Mein Tag» für Administratoren einer neuen Installation: was es braucht, bis Release Master im
/// Alltag trägt. Jeder Schritt hakt sich selbst ab, sobald es die Sache gibt; die Liste lässt sich ausblenden.
/// </summary>
public static class FirstStepsApi
{
    public const string HiddenMeta = "FirstSteps:Hidden";

    public sealed record Step(string Key, string Title, string Why, bool Done, string Href, string Section);

    public static List<Step> Steps(Db db, IConfiguration cfg)
    {
        long N(string sql) => Convert.ToInt64(db.Query(sql, x => x.GetValue(0)).Single());
        var mail = AdminApi.Setting(db, cfg, "Mail:Host").Trim().Length > 0 || AdminApi.Setting(db, cfg, "Mail:PickupDirectory").Trim().Length > 0;
        return
        [
            new("kunde", "Ersten Kunden anlegen", "Kundenkartei mit Kontakten, Freeze-Fenstern und Release-Rhythmus.", N("SELECT COUNT(*) FROM customers") > 0, "#/kunden", ""),
            new("benutzer", "Weitere Personen einladen", "Das Vier-Augen-Prinzip braucht mindestens eine zweite Person zum Prüfen und Freigeben.",
                N("SELECT COUNT(*) FROM users") > 1, "#/einstellungen", "Benutzer und Rollen"),
            new("apps", "Applikationsliste einlesen", "Excel oder Word mit den Applikationen je Kunde; daraus kennt das Release seine Systeme.",
                N("SELECT COUNT(*) FROM applications") > 0, "#/applikationen/import", ""),
            new("tickets", "Ticket-System verbinden", "Direkt anbinden oder einen Export der Changes einlesen; dann prüft das Gate die CAB-Freigabe.",
                HeatState.Load(db).Active, "#/einstellungen", "Ticket-System"),
            new("mail", "E-Mail einrichten", "Für Vorankündigungen und die persönlichen Links an Empfänger. Ohne E-Mail zeigt die App die Links zum Kopieren.",
                mail, "#/einstellungen", "E-Mail"),
            new("release", "Erstes Release anlegen", "Auf «Mein Tag» unter Releases mit «Neues Release».", N("SELECT COUNT(*) FROM releases") > 0, "#/", ""),
        ];
    }

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/first-steps", (Db db, IConfiguration cfg) =>
        {
            var hidden = db.Query("SELECT value FROM meta WHERE key=$a", x => x.GetString(0), HiddenMeta).FirstOrDefault() is { Length: > 0 };
            return Results.Ok(new { hidden = hidden || db.IsDemo, steps = Steps(db, cfg) });
        }).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/first-steps/hide", (ClaimsPrincipal u, Db db) => db.Write(tx =>
        {
            tx.SetMeta(HiddenMeta, AppClock.UtcNow.ToString("o"));
            tx.Audit(u.Login(), "Einstellung geändert", "Erste Schritte ausgeblendet");
            return Results.Ok();
        })).RequireAuthorization(Roles.Admin);
    }
}
