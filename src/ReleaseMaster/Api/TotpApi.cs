using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using ReleaseMaster.Auth;

namespace ReleaseMaster.Api;

public sealed record TotpIn(string? Password, string? Code);

/// <summary>
/// Zwei-Faktor-Anmeldung für eigene Benutzer: unter «Mein Konto» einschalten (Passwort, QR-Code, erster Code),
/// ausschalten, neue Wiederherstellungscodes. Administratoren setzen sie bei anderen zurück, bei Administratoren und
/// Freigebern mit Bestätigung durch eine zweite administrierende Person (wie beim Passwort).
/// </summary>
public static class TotpApi
{
    public const string NotLocal = "Die Zwei-Faktor-Anmeldung gibt es nur bei eigenen Benutzern. Bei Windows oder dem Firmenkonto regelt sie die Firma.";
    private const string WrongPassword = "Das Passwort stimmt nicht.";
    private const string WrongCode = "Der Code stimmt nicht. Bitte den aktuellen Code aus der App eingeben.";
    private const string TooMany = "Zu viele Fehlversuche. Bitte in 5 Minuten erneut versuchen.";

    public static void Map(WebApplication app)
    {
        var state = app.Services.GetRequiredService<AuthState>();

        app.MapGet("/api/auth/totp", (ClaimsPrincipal u, Db db) =>
        {
            var s = state.Mode == AuthModes.Local ? Totp.Load(db, u.Login()) : null;
            return new { available = state.Mode == AuthModes.Local && s is not null, enabled = s is { Enabled: true }, recoveryLeft = s?.RecoveryHashes.Length ?? 0 };
        });

        // Schritt 1: Passwort bestätigen, neuen Schlüssel erzeugen. Er gilt erst, wenn der erste Code aus der App stimmt.
        app.MapPost("/api/auth/totp/setup", (TotpIn input, ClaimsPrincipal u, Db db, LoginThrottle throttle, IDataProtectionProvider dp) =>
        {
            if (Problem(db, u, out var user) is { } fail) return fail;
            if (Totp.Enabled(db, user.Login)) return Http.Fail(409, "Die Zwei-Faktor-Anmeldung ist schon eingeschaltet.");
            if (CheckPassword(input, user, throttle) is { } pw) return pw;
            var secret = Totp.NewSecret();
            db.Write(tx => tx.Exec("UPDATE users SET totp_pending=$a WHERE id=$b", Totp.Protect(dp, user.Id, secret), user.Id));
            var uri = Totp.Uri(secret, user.Login);
            return Results.Ok(new { secret = Totp.Grouped(secret), uri, qr = Totp.QrPng(uri) });
        });

        // Schritt 2: erster Code aus der App. Erst dann gilt der Schlüssel; es gibt zehn Wiederherstellungscodes, nur dieses eine Mal sichtbar.
        app.MapPost("/api/auth/totp/enable", async (TotpIn input, ClaimsPrincipal u, HttpContext ctx, Db db, LoginThrottle throttle, IDataProtectionProvider dp) =>
        {
            if (Problem(db, u, out var user) is { } fail) return fail;
            var s = Totp.Load(db, user.Login)!;
            if (s.Enabled) return Http.Fail(409, "Die Zwei-Faktor-Anmeldung ist schon eingeschaltet.");
            var key = "totp:" + user.Login;
            if (throttle.Blocked(key)) return Http.Fail(429, TooMany);
            var secret = Totp.Unprotect(dp, user.Id, s.Pending);
            if (secret is null) return Http.Fail(409, "Bitte die Einrichtung neu beginnen.");
            if (Totp.Match(secret, input.Code ?? "", AppClock.UtcNow, 0) is not { } step) { throttle.Fail(key); return Http.Fail(400, WrongCode); }
            throttle.Success(key);
            var codes = Totp.NewRecoveryCodes();
            var ok = db.Write(tx =>
            {
                // Nur der Schlüssel, der eben angezeigt wurde: Hat jemand parallel neu begonnen, gilt dieser Code nicht.
                if (tx.Exec("UPDATE users SET totp_secret=totp_pending, totp_pending='', totp_last=$a, totp_recovery=$b WHERE id=$c AND totp_pending=$d AND totp_secret=''",
                        step, string.Join(',', codes.Select(Totp.HashRecovery)), user.Id, s.Pending) != 1) return false;
                Users.EndSessions(tx, user.Id);
                tx.Audit(user.Login, "Zwei-Faktor eingeschaltet", "Authenticator-App, 10 Wiederherstellungscodes, alle anderen Sitzungen beendet");
                return true;
            });
            if (!ok) return Http.Fail(409, "Bitte die Einrichtung neu beginnen.");
            await AuthApi.SignIn(ctx, user.Login);
            return Results.Ok(new { recovery = codes });
        });

        app.MapPost("/api/auth/totp/disable", async (TotpIn input, ClaimsPrincipal u, HttpContext ctx, Db db, LoginThrottle throttle, IDataProtectionProvider dp) =>
        {
            if (Problem(db, u, out var user) is { } fail) return fail;
            if (!Totp.Enabled(db, user.Login)) return Http.Fail(409, "Die Zwei-Faktor-Anmeldung ist nicht eingeschaltet.");
            if (CheckPassword(input, user, throttle) is { } pw) return pw;
            if (CheckCode(input, user, db, throttle, dp) is { } code) return code;
            db.Write(tx =>
            {
                Totp.Clear(tx, user.Id);
                Users.EndSessions(tx, user.Id);
                tx.Audit(user.Login, "Zwei-Faktor ausgeschaltet", "Selbst unter «Mein Konto», alle anderen Sitzungen beendet");
                return 0;
            });
            await AuthApi.SignIn(ctx, user.Login);
            return Results.Ok();
        });

        app.MapPost("/api/auth/totp/recovery", (TotpIn input, ClaimsPrincipal u, Db db, LoginThrottle throttle, IDataProtectionProvider dp) =>
        {
            if (Problem(db, u, out var user) is { } fail) return fail;
            if (!Totp.Enabled(db, user.Login)) return Http.Fail(409, "Die Zwei-Faktor-Anmeldung ist nicht eingeschaltet.");
            if (CheckPassword(input, user, throttle) is { } pw) return pw;
            if (CheckCode(input, user, db, throttle, dp) is { } code) return code;
            var codes = Totp.NewRecoveryCodes();
            db.Write(tx =>
            {
                tx.Exec("UPDATE users SET totp_recovery=$a WHERE id=$b", string.Join(',', codes.Select(Totp.HashRecovery)), user.Id);
                tx.Audit(user.Login, "Zwei-Faktor: neue Wiederherstellungscodes", "Die bisherigen gelten nicht mehr");
                return 0;
            });
            return Results.Ok(new { recovery = codes });
        });

        // Administratoren: Zwei-Faktor einer anderen Person zurücksetzen (Telefon verloren). Regeln wie beim Passwort setzen.
        app.MapPost("/api/users/{id:long}/totp-reset", (long id, ClaimsPrincipal me, Db db) =>
        {
            var u = Users.Get(db, id);
            if (u is null) return Results.NotFound();
            if (state.Mode != AuthModes.Local) return Http.Fail(409, NotLocal);
            if (db.IsDemo) return Http.Fail(409, DemoMode.AccountsBlocked);
            if (u.Login.Equals(me.Login(), StringComparison.OrdinalIgnoreCase))
                return Http.Fail(409, "Die eigene Zwei-Faktor-Anmeldung schalten Sie unter «Mein Konto» aus.");
            if (!Totp.Enabled(db, u.Login)) return Http.Fail(409, $"Bei {u.Login} ist die Zwei-Faktor-Anmeldung nicht eingeschaltet.");
            if (u.PendingChange.Length > 0 && u.PendingChange != PendingChanges.Totp)
                return Http.Fail(409, $"Bei {u.Login} wartet schon eine Änderung auf Bestätigung: {u.PendingChange}.");
            // Wer die Zwei-Faktor-Anmeldung einer anderen administrierenden Person abschaltet, braucht nur noch ihr Passwort.
            // Darum wie beim Passwort: Bestätigen muss eine dritte Person; gibt es sie nicht, hilft nur der Notfallzugang am Server.
            var privileged = Roles.Parse(u.Roles).Intersect(Roles.Privileged).Any();
            var wait = privileged && AdminApi.OtherAdminExists(db, me.Login(), u.Login);
            if (privileged && !wait && AdminApi.OtherAdminExists(db, me.Login()))
                return Http.Fail(409, "Die Zwei-Faktor-Anmeldung einer anderen administrierenden Person zurückzusetzen braucht die Bestätigung durch eine dritte, die es nicht gibt. "
                    + $"Sie kann sie mit einem Wiederherstellungscode selbst ausschalten, sonst bitte den Notfallbefehl «ReleaseMaster notfall-admin {u.Login}» am Server verwenden.");
            db.Write(tx =>
            {
                if (wait)
                {
                    tx.Exec("UPDATE users SET pending_change=$a, pending_change_by=$b, pending_hash='' WHERE id=$c", PendingChanges.Totp, me.Login(), id);
                    tx.Audit(me.Login(), "Zwei-Faktor zurücksetzen beantragt", $"{u.Login}, wartet auf eine zweite administrierende Person");
                }
                else
                {
                    Totp.Clear(tx, id);
                    Users.EndSessions(tx, id);
                    Users.EndFeeds(tx, id);
                    tx.Audit(me.Login(), "Zwei-Faktor zurückgesetzt", $"{u.Login} meldet sich wieder nur mit Passwort an, alle Sitzungen beendet");
                }
                return 0;
            });
            return Results.Ok(new { pending = wait });
        }).RequireAuthorization(Roles.Admin);
    }

    private static IResult? Problem(Db db, ClaimsPrincipal u, out User user)
    {
        user = Users.Find(db, u.Login())!;
        if (user is null || user.PasswordHash.Length == 0) return Http.Fail(409, NotLocal);
        if (db.IsDemo) return Http.Fail(409, DemoMode.AccountsBlocked);
        return null;
    }

    private static IResult? CheckPassword(TotpIn input, User user, LoginThrottle throttle)
    {
        if ((input.Password ?? "").Length > 1000) return Http.Fail(403, WrongPassword);
        // Derselbe Zähler wie beim Passwort ändern: Eine offene Sitzung soll das Passwort nicht beliebig oft durchprobieren.
        var key = "pw:" + user.Login;
        if (throttle.Blocked(key)) return Http.Fail(429, TooMany);
        if (!Passwords.Verify(input.Password ?? "", user.PasswordHash)) { throttle.Fail(key); return Http.Fail(403, WrongPassword); }
        throttle.Success(key);
        return null;
    }

    private static IResult? CheckCode(TotpIn input, User user, Db db, LoginThrottle throttle, IDataProtectionProvider dp)
    {
        var key = "totp:" + user.Login;
        if (throttle.Blocked(key)) return Http.Fail(429, TooMany);
        var code = input.Code ?? "";
        if (code.Length > 100) return Http.Fail(400, WrongCode);
        var (result, _, _) = Totp.Verify(db, dp, user.Login, code);
        if (result == Totp.Check.Ok) { throttle.Success(key); return null; }
        throttle.Fail(key);
        return Http.Fail(400, result == Totp.Check.Unreadable ? Unreadable : WrongCode);
    }

    public const string Unreadable = "Der Schlüssel der Zwei-Faktor-Anmeldung ist auf diesem Server nicht lesbar (zum Beispiel nach einer Wiederherstellung auf einem anderen Server). "
        + "Bitte einen Wiederherstellungscode eingeben oder eine administrierende Person bitten, die Zwei-Faktor-Anmeldung zurückzusetzen.";
}
