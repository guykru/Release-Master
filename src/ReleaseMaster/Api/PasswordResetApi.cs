using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;
using static ReleaseMaster.Auth.PasswordResets;

namespace ReleaseMaster.Api;

public sealed record ForgotIn(string? Login);
public sealed record ResetIn(string? Login, string? Code, string? New);

/// <summary>«Passwort vergessen» für eigene Benutzer (siehe <see cref="PasswordResets"/>).</summary>
public static class PasswordResetApi
{
    /// <summary>Immer dieselbe Antwort, damit niemand herausfindet, welche Benutzernamen es gibt.</summary>
    public const string ForgotAnswer = "Falls es das Konto gibt, ist Ihr Antrag jetzt bei den Administratoren. Ist der Link per Mail eingeschaltet und bei Ihnen eine Mailadresse hinterlegt, kommt stattdessen ein Link per Mail.";
    public const string WrongCode = "Benutzername oder Code stimmt nicht, oder der Code ist abgelaufen.";

    public static void Map(WebApplication app)
    {
        var state = app.Services.GetRequiredService<AuthState>();

        app.MapPost("/api/auth/forgot", (ForgotIn input, HttpContext ctx, Db db, IConfiguration cfg, Mailer mailer, LoginThrottle throttle, ILoggerFactory logs) =>
        {
            if (state.Mode != AuthModes.Local) return Http.Fail(409, "Passwörter gibt es nur bei eigenen Benutzern.");
            // Wie «Passwort setzen»: Im Demo-Modus gälte ein neues Passwort nur in der Demo (DemoMode.AccountsBlocked).
            if (db.IsDemo) return Http.Fail(409, DemoMode.AccountsBlocked);
            var login = input.Login?.Trim() ?? "";
            if (login.Length is 0 or > Limits.Name) return Http.Fail(400, "Bitte den Benutzernamen angeben.");
            var sender = "forgot-ip:" + ctx.Connection.RemoteIpAddress;
            var user = Users.Find(db, login);
            // Wie bei der Anmeldung: am Konto zählen, nicht an der Schreibweise der Eingabe.
            var name = "forgot:" + LoginThrottle.KeyFor(user?.Login, login);
            // Jeder Antrag zählt, auch zu unbekannten Namen: So lässt sich weder der Audit-Trail fluten noch eine Person mit Mails eindecken.
            if (throttle.Blocked(sender, 10) || throttle.Blocked(name, 3)) return Http.Fail(429, "Zu viele Anträge. Bitte in 5 Minuten erneut versuchen.");
            throttle.Fail(sender);
            throttle.Fail(name);

            var eligible = user is { Active: true, PasswordHash.Length: > 0 };
            var email = eligible ? db.Query("SELECT email FROM users WHERE id=$a", r => r.GetString(0), user!.Id).FirstOrDefault() ?? "" : "";
            var baseUrl = AdminApi.Setting(db, cfg, "General:BaseUrl").TrimEnd('/');
            // Link per Mail nur mit fest eingestellter Adresse des Tools: Aus der Anfrage (Host-Kopfzeile) liesse sich sonst
            // ein Link auf einen fremden Server unterschieben.
            var byMail = eligible && email.Length > 0 && !Privileged(user!) && baseUrl.Length > 0 && mailer.Configured
                && AdminApi.Setting(db, cfg, MailSetting).Equals("an", StringComparison.OrdinalIgnoreCase);
            var (token, _) = Tokens.New();
            // Immer genau einmal rechnen, auch ohne Konto: Die Antwortzeit verrät sonst, welcher Weg genommen wurde.
            var tokenHash = Passwords.Hash(token);
            var origin = ctx.Connection.RemoteIpAddress?.ToString() ?? "";

            var created = db.Write(tx =>
            {
                ExpireOld(tx);
                if (!eligible)
                {
                    tx.Audit(AuthApi.AuditName(user, login), "Passwort vergessen: Antrag ohne Folge", "Unbekannter, gesperrter oder nicht eigener Benutzer");
                    return "";
                }
                if (PendingFor(tx, user!.Id) is not null)
                {
                    tx.Audit(user.Login, "Passwort vergessen: Antrag wiederholt", "Es läuft schon ein Antrag, kein neuer angelegt");
                    return "";
                }
                if (byMail)
                {
                    tx.Exec("INSERT INTO password_resets(user_id, kind, state, created_at, origin, code_hash, code_by, code_at, expires_at) VALUES($a,$b,$c,$d,$e,$f,'System',$d,$g)",
                        user.Id, KindMail, Active, Now(), origin, tokenHash, AppClock.UtcNow.Add(CodeLifetime).ToString("o"));
                    tx.Audit(user.Login, "Passwort vergessen: Link per Mail", $"Link an die hinterlegte Mailadresse, gültig {CodeLifetime.TotalMinutes:0} Minuten, Absender {origin}");
                    return KindMail;
                }
                tx.Exec("INSERT INTO password_resets(user_id, kind, state, created_at, origin) VALUES($a,$b,$c,$d,$e)", user.Id, KindAdmin, Open, Now(), origin);
                tx.Audit(user.Login, "Passwort vergessen: Antrag an Administratoren", $"Absender {origin}");
                return KindAdmin;
            });

            // Versand erst nach der Antwort: Die Dauer der Zustellung darf nicht verraten, ob es das Konto gibt.
            var log = logs.CreateLogger("PasswordReset");
            if (created == KindMail)
                _ = Task.Run(() => SendLink(db, mailer, user!, email, $"{baseUrl}/#/passwort-neu?u={Uri.EscapeDataString(user!.Login)}&t={token}", log));
            else if (created == KindAdmin && mailer.Configured)
                _ = Task.Run(() => NotifyAdmins(db, mailer, user!, baseUrl, log));
            return Results.Ok(new { message = ForgotAnswer });
        }).AllowAnonymous();

        app.MapPost("/api/auth/reset", async (ResetIn input, HttpContext ctx, Db db, LoginThrottle throttle) =>
        {
            if (state.Mode != AuthModes.Local) return Http.Fail(409, "Passwörter gibt es nur bei eigenen Benutzern.");
            // Wie «Passwort setzen»: Im Demo-Modus gälte ein neues Passwort nur in der Demo (DemoMode.AccountsBlocked).
            if (db.IsDemo) return Http.Fail(409, DemoMode.AccountsBlocked);
            var login = input.Login?.Trim() ?? "";
            var code = input.Code?.Trim() ?? "";
            if (login.Length is 0 or > Limits.Name || code.Length is 0 or > 200) return Http.Fail(400, WrongCode);
            if ((input.New ?? "").Length < Passwords.MinLength) return Http.Fail(400, $"Das Passwort braucht mindestens {Passwords.MinLength} Zeichen.");
            if (input.New!.Length > 1000) return Http.Fail(400, "Das Passwort ist zu lang.");
            // Eigener Zähler je Adresse: Einlösungen (auch erfolgreiche) sollen die Anmeldung aus demselben Büro nicht sperren.
            var sender = "reset-ip:" + ctx.Connection.RemoteIpAddress;
            var name = "reset:" + login;
            if (throttle.Blocked(name) || throttle.Blocked(sender, LoginThrottle.SenderLimit))
                return Http.Fail(429, "Zu viele Fehlversuche. Bitte in 5 Minuten erneut versuchen.");

            // Vor der Prüfung zählen: Gleichzeitige Rateversuche sehen so schon die Versuche der anderen.
            throttle.Fail(name);
            throttle.Fail(sender);
            var user = Users.Find(db, login);
            var reset = db.Write(tx => { ExpireOld(tx); return user is null ? null : PendingFor(tx, user.Id); });
            var usable = user is { Active: true } && reset is { State: Active };
            var given = reset?.Kind == KindMail ? code : NormalizeCode(code);
            // Auch ohne gültigen Code einmal rechnen, damit die Antwortzeit nichts verrät.
            var matches = Passwords.Verify(given, usable ? reset!.CodeHash : Passwords.Dummy);
            if (!usable || !matches)
            {
                db.Write(tx =>
                {
                    if (usable)
                    {
                        // Zähler in der Datenbank erhöhen und von dort lesen: Gleichzeitige Fehlversuche gehen nicht verloren.
                        tx.Exec("UPDATE password_resets SET tries=tries+1 WHERE id=$a", reset!.Id);
                        var tries = Convert.ToInt32(tx.Scalar("SELECT tries FROM password_resets WHERE id=$a", reset.Id));
                        if (tries >= MaxTries)
                        {
                            tx.Exec("UPDATE password_resets SET state=$a, closed_at=$b, closed_by='System' WHERE id=$c", Expired, Now(), reset.Id);
                            tx.Audit(user!.Login, "Passwort vergessen: Code gesperrt", $"{MaxTries} falsche Eingaben, der Code gilt nicht mehr");
                            return 0;
                        }
                    }
                    tx.Audit(AuthApi.AuditName(user, login), "Passwort vergessen: falscher Code", "");
                    return 0;
                });
                return Http.Fail(400, WrongCode);
            }
            var hash = Passwords.Hash(input.New!);
            var ok = db.Write(tx =>
            {
                // Erst jetzt verbrauchen, in derselben Transaktion: Zwei gleichzeitige Einlösungen ergeben nie zwei Passwörter.
                // Rolle beim Einlösen neu prüfen: Wer seit dem Antrag Administrator oder Freigeber wurde, braucht einen von zwei Personen
                // bestätigten Code (oder es gibt keine zweite administrierende Person). Ein Link per Mail gilt dann nicht mehr.
                var now = tx.Read($"SELECT {User.Columns} FROM users WHERE id=$a", User.Read, user!.Id).SingleOrDefault();
                if (now is not { Active: true }) return false;
                if (Privileged(now) && (reset!.Kind == KindMail || (reset.ConfirmedBy.Length == 0
                    && tx.Read("SELECT login, roles FROM users WHERE active=1", x => (x.GetString(0), x.GetString(1)))
                        .Any(x => !x.Item1.Equals(reset.CodeBy, StringComparison.OrdinalIgnoreCase) && Roles.Parse(x.Item2).Contains(Roles.Admin)))))
                {
                    tx.Exec("UPDATE password_resets SET state=$a, closed_at=$b, closed_by='System' WHERE id=$c", Expired, Now(), reset.Id);
                    tx.Audit(now.Login, "Passwort vergessen: Code ungültig", "Konto ist inzwischen Administrator oder Freigeber, der Code war nicht von einer zweiten Person bestätigt");
                    return false;
                }
                if (tx.Exec("UPDATE password_resets SET state=$a, closed_at=$b, closed_by=$c WHERE id=$d AND state=$e", Done, Now(), user!.Login, reset!.Id, Active) != 1)
                    return false;
                tx.Exec("UPDATE users SET password_hash=$a, password_by='' WHERE id=$b", hash, user.Id);
                // Ein beantragtes, noch nicht bestätigtes Passwort einer administrierenden Person würde das neue sonst später überschreiben.
                tx.Exec("UPDATE users SET pending_change='', pending_change_by='', pending_hash='' WHERE id=$a AND pending_change=$b", user.Id, PendingChanges.Password);
                Users.EndSessions(tx, user.Id);
                Users.EndFeeds(tx, user.Id);
                tx.Audit(user.Login, "Passwort vergessen: neues Passwort gesetzt",
                    (reset.Kind == KindMail ? "Über den Link per Mail" : $"Mit Einmal-Code von {reset.CodeBy}" + (reset.ConfirmedBy.Length > 0 ? $", bestätigt von {reset.ConfirmedBy}" : ""))
                    + ", alle Sitzungen beendet");
                return true;
            });
            if (!ok) return Http.Fail(400, WrongCode);
            throttle.Success(name);
            // Mit Zwei-Faktor meldet das neue Passwort allein nicht an: Anmelden wie gewohnt, mit dem Code aus der App.
            if (Totp.Enabled(db, user!.Login)) return Results.Ok(new { login = true });
            await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
                new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, user!.Login)], CookieAuthenticationDefaults.AuthenticationScheme)));
            db.Write(tx => { tx.Audit(user.Login, "Angemeldet", "Nach neuem Passwort"); return 0; });
            return Results.Ok();
        }).AllowAnonymous();

        // ---------- Administratoren ----------
        app.MapGet("/api/password-resets", (Db db) =>
        {
            var rows = db.Write(tx =>
            {
                ExpireOld(tx);
                return tx.Read($"SELECT r.id, r.kind, r.state, r.created_at, r.origin, r.code_by, r.code_at, r.expires_at, u.id, u.login, u.display, u.roles FROM password_resets r JOIN users u ON u.id=r.user_id WHERE r.state IN ($a,$b,$c) ORDER BY r.id",
                    r => new
                    {
                        id = r.GetInt64(0), kind = r.GetString(1), state = r.GetString(2), createdAt = r.GetString(3), origin = r.GetString(4),
                        codeBy = r.GetString(5), codeAt = r.GetString(6), expiresAt = r.GetString(7), userId = r.GetInt64(8), login = r.GetString(9),
                        display = r.GetString(10), privileged = Roles.Parse(r.GetString(11)).Intersect(Roles.Privileged).Any(),
                    }, Open, AwaitingConfirm, Active);
            });
            return rows;
        }).RequireAuthorization(Roles.Admin);

        // Identität geprüft: Einmal-Code erstellen. Der Code steht nur in dieser Antwort.
        app.MapPost("/api/password-resets/{id:long}/code", (long id, ClaimsPrincipal me, Db db) =>
        {
            if (state.Mode != AuthModes.Local) return Http.Fail(409, "Passwörter gibt es nur bei eigenen Benutzern.");
            // Wie «Passwort setzen»: Im Demo-Modus gälte ein neues Passwort nur in der Demo (DemoMode.AccountsBlocked).
            if (db.IsDemo) return Http.Fail(409, DemoMode.AccountsBlocked);
            var code = NewCode();
            var hash = Passwords.Hash(NormalizeCode(code));
            var wait = false;
            var problem = db.Write(tx =>
            {
                ExpireOld(tx);
                var r = Get(tx, id);
                if (r is null) return "404";
                if (r.State != Open || r.Kind != KindAdmin) return "Dieser Antrag ist nicht mehr offen.";
                var u = tx.Read($"SELECT {User.Columns} FROM users WHERE id=$a", User.Read, r.UserId).Single();
                if (u.Login.Equals(me.Login(), StringComparison.OrdinalIgnoreCase)) return "Ihr eigenes Passwort ändern Sie unter «Mein Konto». Den Code für Sie erstellt eine andere administrierende Person.";
                if (!u.Active) return "Das Konto ist gesperrt.";
                // Wie beim Passwort setzen: Wer Administrator oder Freigeber ist, bekommt einen gültigen Code nur mit einer zweiten Person.
                // Die Person, die das Passwort vergessen hat, kann nicht bestätigen. Gibt es ausser ihr keine zweite administrierende Person,
                // entsteht kein Code (Entscheid Guy 12.12.2026): Sonst löste die erstellende Person ihn selbst ein und bestätigte sich als die andere.
                var admins = tx.Read("SELECT login, roles FROM users WHERE active=1", x => (x.GetString(0), x.GetString(1)))
                    .Where(x => !x.Item1.Equals(me.Login(), StringComparison.OrdinalIgnoreCase) && Roles.Parse(x.Item2).Contains(Roles.Admin)).Select(x => x.Item1).ToList();
                wait = Privileged(u) && admins.Count > 0;
                if (wait && admins.All(x => x.Equals(u.Login, StringComparison.OrdinalIgnoreCase)))
                    return "Für diese Person braucht der Code eine Bestätigung durch eine dritte administrierende Person, die es nicht gibt. "
                        + "Bitte den Notfallbefehl «ReleaseMaster notfall-admin " + u.Login + "» am Server verwenden.";
                var now = Now();
                tx.Exec("UPDATE password_resets SET state=$a, code_hash=$b, code_by=$c, code_at=$d, expires_at=$e WHERE id=$f",
                    wait ? AwaitingConfirm : Active, hash, me.Login(), now, wait ? "" : AppClock.UtcNow.Add(CodeLifetime).ToString("o"), id);
                tx.Audit(me.Login(), "Passwort vergessen: Einmal-Code erstellt", u.Login + (wait ? ", gilt erst nach Bestätigung durch eine zweite administrierende Person" : $", gültig {CodeLifetime.TotalMinutes:0} Minuten"));
                return "";
            });
            if (problem == "404") return Results.NotFound();
            if (problem.Length > 0) return Http.Fail(409, problem);
            return Results.Ok(new { code, pending = wait, minutes = (int)CodeLifetime.TotalMinutes });
        }).RequireAuthorization(Roles.Admin);

        // Zweite Person bestätigt den Code für Administratoren und Freigeber. Ab jetzt läuft die halbe Stunde.
        app.MapPost("/api/password-resets/{id:long}/confirm", (long id, ClaimsPrincipal me, Db db) =>
        {
            var problem = db.Write(tx =>
            {
                ExpireOld(tx);
                var r = Get(tx, id);
                if (r is null) return "404";
                if (r.State != AwaitingConfirm) return "Es wartet nichts auf Bestätigung.";
                var login = tx.Scalar("SELECT login FROM users WHERE id=$a", r.UserId) as string ?? "";
                if (r.CodeBy.Equals(me.Login(), StringComparison.OrdinalIgnoreCase) || login.Equals(me.Login(), StringComparison.OrdinalIgnoreCase))
                    return "403";
                tx.Exec("UPDATE password_resets SET state=$a, confirmed_by=$b, expires_at=$c WHERE id=$d", Active, me.Login(), AppClock.UtcNow.Add(CodeLifetime).ToString("o"), id);
                tx.Audit(me.Login(), "Passwort vergessen: Einmal-Code bestätigt", $"{login}, Code von {r.CodeBy}, gültig {CodeLifetime.TotalMinutes:0} Minuten");
                return "";
            });
            return problem switch
            {
                "404" => Results.NotFound(),
                "403" => Http.Fail(403, "Bestätigen muss eine zweite administrierende Person."),
                { Length: > 0 } p => Http.Fail(409, p),
                _ => Results.Ok(),
            };
        }).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/password-resets/{id:long}/reject", (long id, ClaimsPrincipal me, Db db) =>
        {
            var problem = db.Write(tx =>
            {
                ExpireOld(tx);
                var r = Get(tx, id);
                if (r is null) return "404";
                if (!Pending.Contains(r.State)) return "Dieser Antrag ist schon abgeschlossen.";
                var login = tx.Scalar("SELECT login FROM users WHERE id=$a", r.UserId) as string ?? "";
                tx.Exec("UPDATE password_resets SET state=$a, closed_at=$b, closed_by=$c WHERE id=$d", Rejected, Now(), me.Login(), id);
                tx.Audit(me.Login(), "Passwort vergessen: Antrag abgelehnt", login + (r.State == Active ? ", Code gilt nicht mehr" : ""));
                return "";
            });
            return problem switch
            {
                "404" => Results.NotFound(),
                { Length: > 0 } p => Http.Fail(409, p),
                _ => Results.Ok(),
            };
        }).RequireAuthorization(Roles.Admin);
    }

    private static bool Privileged(User u) => Roles.Parse(u.Roles).Intersect(Roles.Privileged).Any();

    private static void SendLink(Db db, Mailer mailer, User user, string email, string link, ILogger log)
    {
        try
        {
            mailer.Send(email, "Release Master: neues Passwort setzen",
                $"Guten Tag {user.Display}\n\nFür Ihr Konto «{user.Login}» wurde ein neues Passwort angefordert. Über diesen Link setzen Sie es selbst:\n\n{link}\n\n"
                + $"Der Link gilt {CodeLifetime.TotalMinutes:0} Minuten und nur einmal. Bis dahin gilt Ihr bisheriges Passwort weiter.\n\n"
                + "Haben Sie nichts angefordert? Dann ignorieren Sie diese Mail und melden Sie es Ihren Administratoren.\n");
        }
        catch (Exception e)
        {
            // Nicht zustellbar: Der Antrag geht an die Administratoren, damit die Person trotzdem weiterkommt.
            log.LogWarning(e, "Link für neues Passwort an {Login} nicht zustellbar", user.Login);
            db.Write(tx =>
            {
                tx.Exec("UPDATE password_resets SET kind=$a, state=$b, code_hash='', code_by='', code_at='', expires_at='' WHERE user_id=$c AND kind=$d AND state=$e",
                    KindAdmin, Open, user.Id, KindMail, Active);
                tx.Audit("System", "Passwort vergessen: Mail nicht zustellbar", $"{user.Login}, Antrag geht an die Administratoren");
                return 0;
            });
        }
    }

    private static void NotifyAdmins(Db db, Mailer mailer, User user, string baseUrl, ILogger log)
    {
        var admins = db.Query("SELECT login, roles, email FROM users WHERE active=1 AND email<>''", r => (r.GetString(0), r.GetString(1), r.GetString(2)))
            .Where(a => Roles.Parse(a.Item2).Contains(Roles.Admin) && !a.Item1.Equals(user.Login, StringComparison.OrdinalIgnoreCase));
        foreach (var (_, _, email) in admins)
        {
            try
            {
                mailer.Send(email, $"Release Master: {user.Display} hat das Passwort vergessen",
                    $"{user.Display} ({user.Login}) möchte ein neues Passwort.\n\nBitte zuerst prüfen, ob die Anfrage wirklich von dieser Person kommt "
                    + "(Rückruf auf die bekannte Nummer oder persönlich). Dann unter Einstellungen › Benutzer und Rollen einen Einmal-Code erstellen "
                    + "und ihn mündlich weitergeben, nie per Mail oder Chat.\n"
                    + (baseUrl.Length > 0 ? $"\n{baseUrl}/#/einstellungen\n" : ""));
            }
            catch (Exception e) { log.LogWarning(e, "Hinweis an Administratoren nicht zustellbar"); }
        }
    }
}
