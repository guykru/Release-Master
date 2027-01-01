using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using ReleaseMaster.Auth;

namespace ReleaseMaster.Api;

/// <summary>Code: Einmal-Code aus der Authenticator-App oder ein Wiederherstellungscode, wenn die Zwei-Faktor-Anmeldung an ist.</summary>
public sealed record LoginIn(string? Login, string? Password, string? Code = null, string? New = null);
/// <summary>Ersteinrichtung. BaseUrl, Mode und die Angaben zum Firmenkonto nur aus dem geführten Assistenten (Servermodus).</summary>
public sealed record SetupIn(string? Login, string? Display, string? Password, string? Code,
    string? BaseUrl = null, string? Mode = null, string? OidcAuthority = null, string? OidcClientId = null);
public sealed record PasswordIn(string? Current, string? New);

public static class AuthApi
{
    /// <summary>
    /// Name für den Audit-Trail bei einem Versuch ohne gültige Anmeldung. Bekannte Konten mit ihrem Namen; eine unbekannte
    /// Eingabe nur, wenn sie in einer Tabellenkalkulation nicht als Formel gelesen würde (das Nachweis-Paket enthält den
    /// Audit-Trail als CSV mit unveränderten Werten) und keine Steuerzeichen enthält.
    /// </summary>
    public static string AuditName(User? user, string typed)
    {
        if (user is not null) return user.Login;
        var t = typed.Trim();
        return t.Length == 0 || "=+-@".Contains(t[0]) || t.Any(char.IsControl) ? "unbekannt" : t;
    }

    public static void Map(WebApplication app, string dataDir)
    {
        var state = app.Services.GetRequiredService<AuthState>();

        app.MapGet("/api/auth/status", (Db db, DemoMode demo, IConfiguration cfg) =>
        {
            // Ersteinrichtung und Anmeldeart hängen immer an der echten Datenbank, auch im Demo-Modus.
            var needsSetup = SetupWizard.Open(demo.Real, cfg, state);
            // Der vorgegebene Benutzername wird nur für die Ersteinrichtung gebraucht; danach geht er Unangemeldete nichts an.
            return new
            {
                mode = state.Mode, needsSetup, initialAdmin = needsSetup ? cfg["Auth:InitialAdmin"] ?? "" : "",
                // Servermodus: geführter Assistent statt nur «Administrator anlegen».
                guided = needsSetup && string.Equals(cfg["Server:Mode"], "Server", StringComparison.OrdinalIgnoreCase),
                // Im Assistenten wurde eine andere Anmeldeart gewählt; sie gilt erst nach dem Neustart.
                restartPending = AuthSetup.Mode(cfg, demo.Real) != state.Mode,
                demo = db.IsDemo,
            };
        }).AllowAnonymous();

        // Ersteinrichtung: der erste Administrator. Von einem anderen Rechner aus braucht es den Code aus dem Datenverzeichnis.
        app.MapPost("/api/setup", async (SetupIn input, HttpContext ctx, DemoMode demo, IConfiguration cfg, LoginThrottle throttle, IHostApplicationLifetime life) =>
        {
            // Immer die echte Datenbank, auch im Demo-Modus (wie /api/auth/status).
            var db = demo.Real;
            if (state.Mode != AuthModes.Local) return Http.Fail(409, "Die Ersteinrichtung gilt nur für eigene Benutzer.");
            if (!SetupWizard.Open(db, cfg, state)) return Http.Fail(409, "Die Ersteinrichtung ist bereits abgeschlossen.");
            if (SetupWizard.CodeProblem(ctx, cfg, dataDir, input.Code, throttle) is { } codeFail) return codeFail;
            var server = string.Equals(cfg["Server:Mode"], "Server", StringComparison.OrdinalIgnoreCase);
            var baseUrl = input.BaseUrl?.Trim() ?? "";
            if (baseUrl.Length > 0 && SetupWizard.BaseUrlProblem(baseUrl) is { } urlProblem) return Http.Fail(400, urlProblem);
            var mode = AuthModes.All.FirstOrDefault(m => m.Equals(input.Mode ?? AuthModes.Local, StringComparison.OrdinalIgnoreCase));
            if (mode is null) return Http.Fail(400, "Unbekannte Anmeldeart");
            if (mode != AuthModes.Local)
            {
                // Eine andere Anmeldeart nur im Servermodus und nur, wenn sie nicht von aussen festgelegt ist.
                if (!server) return Http.Fail(400, "Die Anmeldeart wählt am Einzelplatz das Setup.");
                if (!string.IsNullOrEmpty(cfg["Auth:Mode"])) return Http.Fail(409, "Die Anmeldeart ist in der Umgebung bzw. in config.json festgelegt.");
                var authority = string.IsNullOrEmpty(cfg["Auth:Oidc:Authority"]) ? input.OidcAuthority?.Trim() ?? "" : null;
                var clientId = string.IsNullOrEmpty(cfg["Auth:Oidc:ClientId"]) ? input.OidcClientId?.Trim() ?? "" : null;
                if (authority?.Length > Limits.Reference || clientId?.Length > Limits.Reference) return Http.Fail(400, "Angabe zum Firmenkonto ist zu lang");
                if (SetupWizard.ModeProblem(mode, cfg, mode == AuthModes.Oidc ? authority : null, mode == AuthModes.Oidc ? clientId : null) is { } modeProblem)
                    return Http.Fail(400, modeProblem);
                if (!SetupWizard.StoreOtherMode(db, cfg, mode, authority, clientId, server ? baseUrl : null))
                    return Http.Fail(409, "Die Ersteinrichtung ist bereits abgeschlossen.");
                File.Delete(Path.Combine(dataDir, "ersteinrichtung.txt"));
                var auto = SetupWizard.AutoRestart(cfg);
                if (auto) SetupWizard.RestartSoon(life);
                return Results.Ok(new { restart = auto ? "auto" : "manual" });
            }
            var login = input.Login?.Trim() ?? "";
            if (cfg["Auth:InitialAdmin"] is { Length: > 0 } initial) login = initial;
            if (login.Length is 0 or > Limits.Name) return Http.Fail(400, "Benutzername fehlt");
            if ((input.Password ?? "").Length < Passwords.MinLength) return Http.Fail(400, $"Das Passwort braucht mindestens {Passwords.MinLength} Zeichen.");
            var display = string.IsNullOrWhiteSpace(input.Display) ? login : input.Display.Trim();
            if (display.Length > Limits.Name) return Http.Fail(400, "Name ist zu lang");
            var roles = Roles.Join([Roles.Admin, Roles.Author, Roles.Reviewer]);
            var hash = Passwords.Hash(input.Password!);
            // Prüfung und Anlage in einem Schritt: zwei gleichzeitige Aufrufe ergeben nie zwei erste Administratoren.
            var created = db.Write(tx =>
            {
                if (tx.Scalar("SELECT 1 FROM users LIMIT 1") is not null) return false;
                // Gleichzeitig wurde eine andere Anmeldeart gespeichert: Dann entsteht kein eigener Benutzer mehr.
                if (tx.Scalar("SELECT value FROM settings WHERE key='Auth:Mode'") is string stored && stored != AuthModes.Local) return false;
                tx.Exec("INSERT INTO users(login, display, roles, password_hash) VALUES($a,$b,$c,$d)", login, display, roles, hash);
                tx.Audit(login, "Ersteinrichtung", $"Erster Administrator {login}, Rollen: {roles}");
                if (server) SetupWizard.StoreBaseUrl(tx, cfg, baseUrl);
                return true;
            });
            if (!created) return Http.Fail(409, "Die Ersteinrichtung ist bereits abgeschlossen.");
            File.Delete(Path.Combine(dataDir, "ersteinrichtung.txt"));
            await SignIn(ctx, login);
            return Results.Ok(new { restart = "" });
        }).AllowAnonymous();

        SetupWizard.Map(app, dataDir);

        app.MapPost("/api/auth/login", async (LoginIn input, HttpContext ctx, Db db, DemoMode demo, LoginThrottle throttle, IDataProtectionProvider dp) =>
        {
            // Im Demo-Modus prüft die Anmeldung Kopien der echten Konten. Darum steht sie auch im echten Audit-Trail:
            // Die Demo-Kette verschwindet beim Beenden, Rateversuche sollen aber eine Spur hinterlassen.
            void AlsoReal(string who, string action)
            {
                if (db.IsDemo) demo.Real.Write(tx => { tx.Audit(who, action, "Im Demo-Modus"); return 0; });
            }
            if (state.Mode != AuthModes.Local) return Http.Fail(409, "Die Anmeldung läuft über " + (state.Mode == AuthModes.Windows ? "Windows" : "das Firmenkonto") + ".");
            var login = input.Login?.Trim() ?? "";
            // Überlange Namen gibt es nicht; sie sollen weder den Audit-Trail noch die Sperrliste füllen.
            if (login.Length > Limits.Name || (input.Password ?? "").Length > 1000) return Http.Fail(401, "Benutzername oder Passwort stimmt nicht.");
            // Zusätzlich je Absender: Wer viele verschiedene Namen durchprobiert, füllt sonst unbegrenzt den Audit-Trail.
            var sender = "ip:" + ctx.Connection.RemoteIpAddress;
            // Eigener Schlüsselraum für Namen: Ein Anmeldename wie «setup:10.0.0.5» darf nie die Bremse eines Absenders treffen.
            // Gezählt wird am Konto, wie es in der Datenbank steht: SQL Server findet «ａdmin» (andere Breite, Akzente je nach
            // Sortierung) als «admin». Mit der rohen Eingabe als Schlüssel bekäme jede Schreibweise eine eigene Bremse.
            var user = Users.Find(db, login);
            var name = "user:" + LoginThrottle.KeyFor(user?.Login, login);
            var pair = LoginThrottle.Pair(name, sender);
            if (throttle.Blocked(pair) || throttle.Blocked(name, LoginThrottle.AccountLimit) || throttle.Blocked(sender, LoginThrottle.SenderLimit))
                return Http.Fail(429, "Zu viele Fehlversuche. Bitte in 5 Minuten erneut versuchen.");
            var usable = user is { Active: true, PasswordHash.Length: > 0 };
            // Auch für unbekannte Namen rechnen, damit die Antwortzeit nicht verrät, welche Konten es gibt.
            var matches = Passwords.Verify(input.Password ?? "", usable ? user!.PasswordHash : Passwords.Dummy);
            if (user is null || !usable || !matches)
            {
                throttle.Fail(pair);
                throttle.Fail(name);
                throttle.Fail(sender);
                var who = AuditName(user, login);
                db.Write(tx => { tx.Audit(who, "Anmeldung fehlgeschlagen", ""); return 0; });
                AlsoReal(who, "Anmeldung fehlgeschlagen");
                return Http.Fail(401, "Benutzername oder Passwort stimmt nicht.");
            }
            // Passwort von jemand anderem gesetzt (Startpasswort, Zurücksetzen): Eine Sitzung gibt es erst mit einem eigenen.
            // Die Seite fragt danach und schickt die Anmeldung nochmals mit «new». Geprüft vor dem Zwei-Faktor-Code, weil
            // ein Code nur einmal gilt. In der Demo nicht: Dort gälte das neue Passwort nur in der Demo (AccountsBlocked).
            var newHash = "";
            if (user.MustChangePassword && !db.IsDemo)
            {
                var chosen = input.New ?? "";
                if (chosen.Length == 0) return Results.Ok(new { mustChange = true, minLength = Passwords.MinLength });
                if (chosen.Length > 1000) return Http.Fail(400, "Das Passwort ist zu lang.");
                if (chosen.Length < Passwords.MinLength) return Http.Fail(400, $"Das neue Passwort braucht mindestens {Passwords.MinLength} Zeichen.");
                if (chosen == input.Password) return Http.Fail(400, "Bitte ein anderes Passwort wählen als das bisherige.");
                newHash = Passwords.Hash(chosen);
            }
            // Zwei-Faktor: immer gegen die echte Datenbank, auch im Demo-Modus. Sonst liesse sich ein Code in der Demo
            // ein zweites Mal verwenden, und ein dort verbrauchter Wiederherstellungscode gälte im echten Betrieb weiter.
            var detail = "";
            if (Totp.Enabled(demo.Real, user.Login))
            {
                var code = input.Code?.Trim() ?? "";
                // Passwort stimmt, Code fehlt: die Seite fragt nach dem Code und schickt beides nochmals.
                if (code.Length == 0) return Results.Ok(new { needCode = true });
                if (throttle.CodeBlockedUntil(name) is { } until)
                    return Http.Fail(429, $"Zu viele falsche Codes. Die Anmeldung ist bis {AppClock.ToLocal(until):dd.MM.yyyy HH:mm} gesperrt. Ein Administrator kann die Zwei-Faktor-Anmeldung zurücksetzen.");
                var (check, recovery, left) = code.Length > 100 ? (Totp.Check.Wrong, false, 0) : Totp.Verify(demo.Real, dp, user.Login, code);
                if (check != Totp.Check.Ok)
                {
                    throttle.Fail(pair);
                    throttle.Fail(name);
                    throttle.Fail(sender);
                    var lockedUntil = throttle.CodeFail(name);
                    db.Write(tx => { tx.Audit(user.Login, "Anmeldung fehlgeschlagen", "Zwei-Faktor-Code falsch"
                        + (lockedUntil is { } l ? $", Zwei-Faktor-Anmeldung gesperrt bis {AppClock.ToLocal(l):dd.MM.yyyy HH:mm}" : "")); return 0; });
                    AlsoReal(user.Login, "Anmeldung fehlgeschlagen");
                    return Http.Fail(401, check == Totp.Check.Unreadable ? TotpApi.Unreadable : "Der Code stimmt nicht.");
                }
                detail = recovery ? $"Mit Wiederherstellungscode, noch {left} übrig" : "Mit Zwei-Faktor-Code";
            }
            throttle.Success(pair);
            throttle.Success(name);
            if (detail.Length > 0) throttle.CodeSuccess(name);
            if (newHash.Length > 0)
                db.Write(tx =>
                {
                    tx.Exec("UPDATE users SET password_hash=$a, password_by='' WHERE id=$b", newHash, user.Id);
                    // Sitzungen und Kalender-Abo aus der Zeit mit dem fremd gesetzten Passwort gelten nicht mehr.
                    Users.EndSessions(tx, user.Id);
                    Users.EndFeeds(tx, user.Id);
                    tx.Audit(user.Login, "Passwort geändert", $"Eigenes Passwort bei der Anmeldung gewählt (bisheriges gesetzt von {user.PasswordBy})");
                    return 0;
                });
            await SignIn(ctx, user.Login);
            db.Write(tx => { tx.Audit(user.Login, "Angemeldet", detail); return 0; });
            AlsoReal(user.Login, "Angemeldet");
            return Results.Ok();
        }).AllowAnonymous();

        app.MapGet("/api/auth/oidc", () => Results.Challenge(new AuthenticationProperties { RedirectUri = "/" }, [AuthSetup.OidcScheme]))
            .AllowAnonymous();

        app.MapPost("/api/auth/logout", async (HttpContext ctx, Db db, DemoMode demo, IConfiguration cfg) =>
        {
            // Abmelden beendet alle Sitzungen dieser Person, auch auf anderen Geräten und in kopierten Cookies.
            if (ctx.User.HasClaim(c => c.Type == AuthSetup.ActiveClaim) && Users.Find(db, ctx.User.Login()) is { } user)
            {
                db.Write(tx => { Users.EndSessions(tx, user.Id); return 0; });
                // Auch für das echte Konto: Sonst gälte ein kopiertes Cookie nach dem Ende der Demo wieder.
                if (db.IsDemo && Users.Find(demo.Real, user.Login) is { } real)
                    demo.Real.Write(tx => { Users.EndSessions(tx, real.Id); return 0; });
            }
            await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            // Firmenkonto (OIDC): Auch beim Anbieter abmelden, sonst meldet «Anmelden mit SSO» am geteilten Rechner
            // die vorherige Person ohne Rückfrage wieder an. Die Seite leitet dorthin weiter.
            if (state.Mode == AuthModes.Oidc)
                return Results.Ok(new { logoutUrl = await OidcLogoutUrl(ctx, db, cfg) });
            // Windows-Anmeldung: Der Browser meldet beim nächsten Aufruf automatisch wieder an.
            return Results.Ok(new { windows = state.Mode == AuthModes.Windows });
        }).AllowAnonymous();

        app.MapGet("/api/auth/me", (ClaimsPrincipal u, Db db) =>
        {
            var user = Users.Find(db, u.Login());
            return new
            {
                login = u.Login(), display = u.Display(), roles = u.RoleList(),
                pendingRoles = Roles.Parse(user?.PendingRoles ?? ""), mode = state.Mode,
                canChangePassword = state.Mode == AuthModes.Local,
                workflow = Domain.Workflow.Current(db),
                demo = db.IsDemo,
            };
        });

        app.MapPost("/api/auth/password", async (PasswordIn input, ClaimsPrincipal u, HttpContext ctx, Db db, LoginThrottle throttle) =>
        {
            var user = Users.Find(db, u.Login());
            if (state.Mode != AuthModes.Local || user is null) return Http.Fail(409, "Passwörter gibt es nur bei eigenen Benutzern.");
            if (db.IsDemo) return Http.Fail(409, DemoMode.AccountsBlocked);
            if ((input.Current ?? "").Length > 1000 || (input.New ?? "").Length > 1000) return Http.Fail(400, "Das Passwort ist zu lang.");
            // Wie bei der Anmeldung gebremst: Eine offene Sitzung soll das bisherige Passwort nicht beliebig oft durchprobieren können.
            var key = "pw:" + user.Login;
            if (throttle.Blocked(key)) return Http.Fail(429, "Zu viele Fehlversuche. Bitte in 5 Minuten erneut versuchen.");
            if (!Passwords.Verify(input.Current ?? "", user.PasswordHash)) { throttle.Fail(key); return Http.Fail(403, "Das bisherige Passwort stimmt nicht."); }
            if ((input.New ?? "").Length < Passwords.MinLength) return Http.Fail(400, $"Das Passwort braucht mindestens {Passwords.MinLength} Zeichen.");
            throttle.Success(key);
            db.Write(tx =>
            {
                tx.Exec("UPDATE users SET password_hash=$a, password_by='' WHERE id=$b", Passwords.Hash(input.New!), user.Id);
                Users.EndSessions(tx, user.Id);
                Users.EndFeeds(tx, user.Id);
                tx.Audit(user.Login, "Passwort geändert", "Alle anderen Sitzungen beendet");
                return 0;
            });
            // Diese Sitzung bleibt, alle anderen sind mit dem neuen Stempel ungültig.
            await SignIn(ctx, user.Login);
            return Results.Ok();
        });

        app.MapGet("/api/presence", (string? where, ClaimsPrincipal u) =>
        {
            Presence.Touch(u.Login(), u.Display(), where is { Length: > 100 } ? where[..100] : where);
            return Presence.Active();
        });
    }

    internal static Task SignIn(HttpContext ctx, string login) => ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
        new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, login)], CookieAuthenticationDefaults.AuthenticationScheme)));

    /// <summary>Abmeldeadresse des OIDC-Anbieters (end_session_endpoint) mit Rücksprung auf die App, oder null.</summary>
    private static async Task<string?> OidcLogoutUrl(HttpContext ctx, Db db, IConfiguration cfg)
    {
        try
        {
            var options = ctx.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions>>().Get(AuthSetup.OidcScheme);
            if (options.ConfigurationManager is null) return null;
            var conf = await options.ConfigurationManager.GetConfigurationAsync(ctx.RequestAborted);
            if (string.IsNullOrEmpty(conf.EndSessionEndpoint) || !Uri.TryCreate(conf.EndSessionEndpoint, UriKind.Absolute, out var end) || end.Scheme != "https") return null;
            var back = AdminApi.Setting(db, cfg, "General:BaseUrl").TrimEnd('/');
            if (back.Length == 0) back = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
            var sep = end.Query.Length > 0 ? "&" : "?";
            return $"{end}{sep}client_id={Uri.EscapeDataString(options.ClientId ?? "")}&post_logout_redirect_uri={Uri.EscapeDataString(back + "/")}";
        }
        catch (Exception) { return null; }
    }
}

public static class Http
{
    /// <summary>Fehler mit Text für die Oberfläche, im gleichen Format wie die übrigen Fehlermeldungen.</summary>
    public static IResult Fail(int status, string message) => Results.Json(message, statusCode: status);
}
