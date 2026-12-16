using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

/// <summary>
/// «Erste Schritte» auf «Mein Tag» einer neuen Installation: was es braucht, bis Release Master im Alltag trägt.
/// Jede Person sieht nur die Schritte, die ihre Rollen erlauben (Kunden, Applikationen und Releases für Autoren;
/// Benutzer, Ticket-System und E-Mail für Administratoren). Jeder Schritt hakt sich selbst ab, sobald es die Sache gibt.
/// Ausblenden durch einen Administrator gilt für alle, durch andere Personen nur für sie selbst.
/// </summary>
public static class FirstStepsApi
{
    public const string HiddenMeta = "FirstSteps:Hidden";

    public sealed record Step(string Key, string Title, string Why, bool Done, string Href, string Section, string Role);

    /// <summary>Ausblenden nur für diese Person (Personen ohne Administrator-Rolle).</summary>
    public static string HiddenMetaFor(string login) => HiddenMeta + ":" + login.ToLowerInvariant();

    public static List<Step> Steps(Db db, IConfiguration cfg)
    {
        long N(string sql) => Convert.ToInt64(db.Query(sql, x => x.GetValue(0)).Single());
        var mail = AdminApi.Setting(db, cfg, "Mail:Host").Trim().Length > 0 || AdminApi.Setting(db, cfg, "Mail:PickupDirectory").Trim().Length > 0;
        return
        [
            new("kunde", "Ersten Kunden anlegen", "Kundenkartei mit Kontakten, Freeze-Fenstern und Release-Rhythmus.", N("SELECT COUNT(*) FROM customers") > 0, "#/kunden", "", Roles.Author),
            new("benutzer", "Weitere Personen einladen", "Das Vier-Augen-Prinzip braucht mindestens eine zweite Person zum Prüfen und Freigeben.",
                N("SELECT COUNT(*) FROM users") > 1, "#/einstellungen", "Benutzer und Rollen", Roles.Admin),
            new("apps", "Applikationsliste einlesen", "Excel oder Word mit den Applikationen je Kunde; daraus kennt das Release seine Systeme.",
                N("SELECT COUNT(*) FROM applications") > 0, "#/applikationen/import", "", Roles.Author),
            new("tickets", "Ticket-System verbinden", "Direkt anbinden oder einen Export der Changes einlesen; dann prüft das Gate die CAB-Freigabe.",
                HeatState.Load(db).Active, "#/einstellungen", "Ticket-System", Roles.Admin),
            new("mail", "E-Mail einrichten", "Für Vorankündigungen und die persönlichen Links an Empfänger. Ohne E-Mail zeigt die App die Links zum Kopieren.",
                mail, "#/einstellungen", "E-Mail", Roles.Admin),
            new("release", "Erstes Release anlegen", "Auf «Mein Tag» unter Releases mit «Neues Release».", N("SELECT COUNT(*) FROM releases") > 0, "#/", "", Roles.Author),
        ];
    }

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/first-steps", (ClaimsPrincipal u, Db db, IConfiguration cfg) =>
        {
            bool Meta(string key) => db.Query("SELECT value FROM meta WHERE key=$a", x => x.GetString(0), key).FirstOrDefault() is { Length: > 0 };
            var hidden = Meta(HiddenMeta) || Meta(HiddenMetaFor(u.Login()));
            return Results.Ok(new { hidden = hidden || db.IsDemo, steps = Steps(db, cfg).Where(x => u.IsInRole(x.Role)).ToList() });
        }).RequireAuthorization();

        app.MapPost("/api/first-steps/hide", (ClaimsPrincipal u, Db db) => db.Write(tx =>
        {
            var all = u.IsInRole(Roles.Admin);
            if (!all && !u.IsInRole(Roles.Author)) return Results.Forbid();
            tx.SetMeta(all ? HiddenMeta : HiddenMetaFor(u.Login()), AppClock.UtcNow.ToString("o"));
            tx.Audit(u.Login(), "Einstellung geändert", all ? "Erste Schritte ausgeblendet" : "Erste Schritte für sich ausgeblendet");
            return Results.Ok();
        })).RequireAuthorization();
    }
}
