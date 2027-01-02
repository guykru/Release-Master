using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Authorization;

namespace ReleaseMaster.Auth;

public static class Roles
{
    public const string Reader = "Leser", Author = "Autor", Reviewer = "Prüfer", Approver = "Freigeber", Admin = "Administrator";
    public static readonly string[] All = [Reader, Author, Reviewer, Approver, Admin];
    /// <summary>Diese Rollen werden erst wirksam, wenn eine zweite administrierende Person sie bestätigt.</summary>
    public static readonly string[] Privileged = [Approver, Admin];

    public static string[] Parse(string s) => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(All.Contains).Distinct().ToArray();
    public static string Join(IEnumerable<string> roles) => string.Join(',', All.Where(roles.Contains));
}

public static class AuthModes
{
    public const string Windows = "Windows", Oidc = "Oidc", Local = "Local";
    public static readonly string[] All = [Windows, Oidc, Local];
}

/// <summary>Anmeldung: Windows (Negotiate), OpenID Connect oder eigene Benutzer. Die Art steht in Auth:Mode.</summary>
public static class AuthSetup
{
    public const string ActiveClaim = "rm_active", DisplayClaim = "rm_display", OidcScheme = "oidc";
    public const string AuditPolicy = "Audit", WorkPolicy = "Mitarbeit", KpiPolicy = "Kennzahlen";
    private const string StartItem = "rm_start", StampItem = "rm_stamp";

    /// <summary>Nach dieser Zeit braucht es eine neue Anmeldung, auch wenn die Sitzung ständig benutzt wurde.</summary>
    public static readonly TimeSpan MaxSession = TimeSpan.FromHours(12);

    /// <summary>Die Anmeldeart. Eine Änderung in den Einstellungen gilt ab dem nächsten Start des Dienstes.</summary>
    public static string Mode(IConfiguration cfg, Db db)
    {
        var stored = db.Query("SELECT value FROM settings WHERE key='Auth:Mode'", r => r.GetString(0)).FirstOrDefault();
        var mode = stored ?? cfg["Auth:Mode"] ?? AuthModes.Local;
        return AuthModes.All.FirstOrDefault(m => m.Equals(mode, StringComparison.OrdinalIgnoreCase)) ?? AuthModes.Local;
    }

    public static void Add(WebApplicationBuilder builder, Db db)
    {
        var mode = Mode(builder.Configuration, db);
        builder.Services.AddSingleton(new AuthState(mode));
        builder.Services.AddSingleton<LoginThrottle>();
        builder.Services.AddTransient<IClaimsTransformation, RoleLoader>();

        var auth = builder.Services.AddAuthentication(o =>
        {
            o.DefaultScheme = mode == AuthModes.Windows ? NegotiateDefaults.AuthenticationScheme : CookieAuthenticationDefaults.AuthenticationScheme;
        });
        auth.AddCookie(o =>
        {
            o.Cookie.Name = "rm_session";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            o.ExpireTimeSpan = TimeSpan.FromMinutes(30);
            o.SlidingExpiration = true;
            // Eine API antwortet mit Statuscodes statt mit Umleitungen auf eine Anmeldeseite.
            o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
            o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
            // Jede Sitzung trägt ihren Beginn und den Stempel des Benutzers. Abmelden, Passwortwechsel und Sperren
            // ändern den Stempel; damit ist auch ein kopiertes Cookie sofort wertlos.
            o.Events.OnSigningIn = c =>
            {
                c.Properties.Items[StartItem] = DateTimeOffset.UtcNow.ToString("o");
                // Die Datenbank der Anfrage: im Demo-Modus die Demo-Datenbank (mit denselben Benutzern).
                var current = c.HttpContext.RequestServices.GetRequiredService<Db>();
                c.Properties.Items[StampItem] = Users.Find(current, c.Principal?.Identity?.Name ?? "")?.SessionStamp ?? "";
                return Task.CompletedTask;
            };
            o.Events.OnValidatePrincipal = async c =>
            {
                var started = c.Properties.Items.TryGetValue(StartItem, out var s)
                    && DateTimeOffset.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? t : (DateTimeOffset?)null;
                c.Properties.Items.TryGetValue(StampItem, out var stamp);
                var current = Users.Find(c.HttpContext.RequestServices.GetRequiredService<Db>(), c.Principal?.Identity?.Name ?? "")?.SessionStamp ?? "";
                if (started is null || DateTimeOffset.UtcNow - started > MaxSession || (stamp ?? "") != current)
                {
                    c.RejectPrincipal();
                    await c.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                }
            };
        });
        if (mode == AuthModes.Windows) auth.AddNegotiate();
        if (mode == AuthModes.Oidc)
        {
            var cfg = builder.Configuration;
            auth.AddOpenIdConnect(OidcScheme, o =>
            {
                o.Authority = cfg["Auth:Oidc:Authority"];
                o.ClientId = cfg["Auth:Oidc:ClientId"];
                o.ClientSecret = cfg["Auth:Oidc:ClientSecret"];
                o.ResponseType = "code";
                o.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                o.MapInboundClaims = false;
                o.Scope.Add("profile");
                o.Scope.Add("email");
                o.TokenValidationParameters.NameClaimType = "preferred_username";
            });
        }

        builder.Services.AddAuthorization(o =>
        {
            o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireClaim(ActiveClaim).Build();
            foreach (var role in Roles.All)
                o.AddPolicy(role, p => p.RequireAuthenticatedUser().RequireClaim(ActiveClaim).RequireRole(role));
            o.AddPolicy("Pruefen", p => p.RequireClaim(ActiveClaim).RequireRole(Roles.Reviewer, Roles.Approver));
            // Namen und Adressen der Empfänger: für alle, die am Release arbeiten, nicht für reine Leser.
            o.AddPolicy(WorkPolicy, p => p.RequireClaim(ActiveClaim).RequireRole(Roles.Author, Roles.Reviewer, Roles.Approver, Roles.Admin));
            // Der Audit-Trail nennt alle Benutzer und Vorgänge; Leser und Autoren brauchen ihn nicht.
            o.AddPolicy(AuditPolicy, p => p.RequireClaim(ActiveClaim).RequireRole(Roles.Reviewer, Roles.Approver, Roles.Admin));
            // Kennzahlen über alle Releases: für Freigeber und Administratoren (Optimierung 3).
            o.AddPolicy(KpiPolicy, p => p.RequireClaim(ActiveClaim).RequireRole(Roles.Approver, Roles.Admin));
        });
    }

    public static string Login(this ClaimsPrincipal u) => u.Identity?.Name ?? "";
    public static string Display(this ClaimsPrincipal u) => u.FindFirst(DisplayClaim)?.Value ?? u.Login();
    public static string[] RoleList(this ClaimsPrincipal u) => Roles.All.Where(u.IsInRole).ToArray();

    /// <summary>
    /// Ersteinrichtung ohne Code: nur am Einzelplatz und nur vom selben Rechner. Auf einem Server teilen sich oft mehrere
    /// Personen den Rechner (Terminalserver), oder ein Proxy davor lässt jede Anfrage lokal aussehen; dort gilt immer der Code.
    /// </summary>
    public static bool TrustedLocal(HttpContext ctx, IConfiguration cfg) =>
        !string.Equals(cfg["Server:Mode"], "Server", StringComparison.OrdinalIgnoreCase)
        && ctx.Connection.RemoteIpAddress is { } remote && System.Net.IPAddress.IsLoopback(remote);

    /// <summary>Für eigene Benutzer: Code für die Ersteinrichtung, liegt im Datenverzeichnis.</summary>
    public static string EnsureSetupCode(string dataDir)
    {
        var file = Path.Combine(dataDir, "ersteinrichtung.txt");
        // Eine leere oder abgeschnittene Datei (voller Datenträger, Absturz beim Schreiben) ergäbe einen leeren Code,
        // der zu jeder Eingabe ohne Hex-Ziffern passt. Dann gilt ein neuer Code.
        if (File.Exists(file) && File.ReadAllText(file).Trim() is { Length: >= 12 } known && known.All(char.IsAsciiHexDigit)) return known.ToUpperInvariant();
        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(6));
        var tmp = file + ".neu";
        File.WriteAllText(tmp, code);
        File.Move(tmp, file, overwrite: true);
        return code;
    }
}

public sealed record AuthState(string Mode);

/// <summary>Lädt bei jeder Anfrage die Rollen aus der Datenbank, damit Änderungen sofort gelten.</summary>
public sealed class RoleLoader(Db db, IConfiguration cfg, AuthState state, DemoMode? demo = null) : IClaimsTransformation
{
    private const string Mine = "rm";

    private static bool Foreign(Claim c) => c.Type.StartsWith("rm_", StringComparison.Ordinal) || c.Type == ClaimTypes.Role;

    /// <summary>Entfernt eigene Claim-Typen und Rollen aus einer Identität von aussen; unverändert, wenn sie keine hat.</summary>
    private static ClaimsIdentity Clean(ClaimsIdentity i) => !i.Claims.Any(Foreign) ? i
        : new ClaimsIdentity(i.Claims.Where(c => !Foreign(c)), i.AuthenticationType, i.NameClaimType, i.RoleClaimType);

    public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal p)
    {
        // Nur die eigene, hier angehängte Identität zählt als geprüft. Gleichnamige Claims von aussen (z. B. im OIDC-Token mit
        // MapInboundClaims=false) dürfen die Prüfung gegen die Datenbank nicht überspringen und keine Rollen mitbringen.
        if (p.Identity?.IsAuthenticated != true || p.Identities.Any(i => i.AuthenticationType == Mine))
            return Task.FromResult(p);
        var login = p.Login();
        var user = Users.Find(db, login) ?? AutoCreate(p, login);
        var id = new ClaimsIdentity(Mine);
        id.AddClaim(new Claim("rm_checked", "1"));
        if (user is { Active: true } && state.Mode == AuthModes.Oidc && !SubjectFits(user, p)) user = null;
        if (user is { Active: true })
        {
            id.AddClaim(new Claim(AuthSetup.ActiveClaim, "1"));
            id.AddClaim(new Claim(AuthSetup.DisplayClaim, user.Display));
            var roles = Roles.Parse(user.Roles).ToList();
            // Bei Windows-Anmeldung bleibt die AD-Gruppe die Quelle für die Administratorrolle.
            // Nur unter Windows abgleichen: Im Container liest die App keine AD-Gruppen, dort gälte sonst niemand als Mitglied.
            if (state.Mode == AuthModes.Windows && cfg["Auth:AdminGroup"] is { Length: > 0 } g)
            {
                if (OperatingSystem.IsWindows()) roles = SyncAdminGroup(user, roles, p.IsInRole(g), g, GroupKnown(g));
                else if (p.IsInRole(g) && !roles.Contains(Roles.Admin)) roles.Add(Roles.Admin);
            }
            foreach (var r in roles) id.AddClaim(new Claim(ClaimTypes.Role, r));
            Presence.Touch(login, user.Display);
        }
        var result = new ClaimsPrincipal(p.Identities.Select(Clean));
        result.AddIdentity(id);
        return Task.FromResult(result);
    }

    /// <summary>
    /// Gleicht die Administratorrolle mit der AD-Gruppe ab und hält das Ergebnis in der Datenbank fest. So zählen
    /// Gruppenmitglieder beim Vier-Augen-Prinzip als zweite Person, und wer die Gruppe verlässt, verliert die Rolle.
    /// Nicht entzogen wird sie der im Setup festgelegten Person (Auth:InitialAdmin) und der letzten aktiven
    /// administrierenden Person: Ein Tippfehler im Gruppennamen soll niemanden aussperren.
    /// </summary>
    /// <param name="groupKnown">Die Gruppe lässt sich im Verzeichnis auflösen. Wenn nicht (Tippfehler, umbenannt, Verzeichnis
    /// gerade nicht erreichbar), wird niemandem die Rolle entzogen: Sonst bliebe nach und nach nur eine Person übrig.</param>
    public List<string> SyncAdminGroup(User user, List<string> roles, bool member, string group, bool groupKnown = true)
    {
        var has = roles.Contains(Roles.Admin);
        if (member == has) return roles;
        if (!member && !groupKnown) return roles;
        if (!member && (user.Login.Equals(cfg["Auth:InitialAdmin"], StringComparison.OrdinalIgnoreCase) || !Api.AdminApi.OtherAdminExists(db, user.Login))) return roles;
        var next = member ? roles.Append(Roles.Admin).ToList() : roles.Where(r => r != Roles.Admin).ToList();
        if (next.Count == 0) next.Add(Roles.Reader);
        var joined = Roles.Join(next);
        db.Write(tx =>
        {
            // Nur wenn die Rollen noch so sind wie gelesen: Zwei gleichzeitige Anfragen schreiben nicht doppelt.
            if (tx.Exec("UPDATE users SET roles=$a WHERE id=$b AND roles=$c", joined, user.Id, user.Roles) > 0)
                tx.Audit("System", member ? "Administratorrolle aus AD-Gruppe" : "Administratorrolle entzogen (AD-Gruppe)",
                    $"{user.Login}: {(member ? "ist Mitglied von" : "ist nicht mehr Mitglied von")} {group}, Rollen: {joined}");
            return 0;
        });
        return next;
    }

    /// <summary>Schlüssel in meta: feste Kennung (sub) des Firmenkontos, das zu diesem Benutzer gehört.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (bool Known, DateTime At)> Groups = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gibt es die Gruppe im Verzeichnis? Das Ergebnis gilt fünf Minuten. Eine unbekannte Gruppe wird einmal gemeldet.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool GroupKnown(string group)
    {
        if (Groups.TryGetValue(group, out var c) && c.At > DateTime.UtcNow.AddMinutes(-5)) return c.Known;
        bool known;
        try { new System.Security.Principal.NTAccount(group).Translate(typeof(System.Security.Principal.SecurityIdentifier)); known = true; }
        catch (Exception e) when (e is System.Security.Principal.IdentityNotMappedException or SystemException) { known = false; }
        if (!known && !(Groups.TryGetValue(group, out var before) && !before.Known))
            Console.Error.WriteLine($"Warnung: Die Gruppe «{group}» (Auth:AdminGroup) lässt sich nicht auflösen. Die Administratorrolle wird niemandem entzogen, bis die Gruppe wieder gefunden wird.");
        Groups[group] = (known, DateTime.UtcNow);
        return known;
    }

    public static string SubjectKey(long userId) => "oidc_sub:" + userId;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> Reported = new();

    /// <summary>
    /// Firmenkonto (OIDC): Der Anmeldename (preferred_username) lässt sich beim Anbieter oft ändern oder neu vergeben.
    /// Darum merkt sich die erste Anmeldung die feste Kennung «sub»; später muss sie stimmen. Passt sie nicht, gilt die
    /// Person als nicht angemeldet. Neu binden: Konto sperren und wieder aktivieren.
    /// </summary>
    private bool SubjectFits(User user, ClaimsPrincipal p)
    {
        var sub = p.FindFirst("sub")?.Value ?? "";
        // Die Bindung liegt in der echten Datenbank: Die Demo kopiert die Konten, aber nicht ihre Kennungen. Nur ein Konto,
        // das es allein in der Demo gibt (dort zum ersten Mal angemeldet), wird in der Demo gebunden.
        var store = db;
        if (demo is { Active: true } && !ReferenceEquals(demo.Real, store) && Users.Find(demo.Real, user.Login) is { } real) { store = demo.Real; user = real; }
        var key = SubjectKey(user.Id);
        var bound = store.Query("SELECT value FROM meta WHERE key=$a", r => r.GetString(0), key).FirstOrDefault();
        // Ohne (oder mit überlanger) Kennung lässt sich nichts binden. Ist schon eine gebunden, gilt der Name allein nicht mehr.
        if (sub.Length == 0 || sub.Length > 400) return string.IsNullOrEmpty(bound);
        if (bound == sub) return true;
        if (string.IsNullOrEmpty(bound))
        {
            store.Write(tx => { tx.InsertIgnore("meta", ["key"], ["key", "value"], key, sub); return 0; });
            return store.Query("SELECT value FROM meta WHERE key=$a", r => r.GetString(0), key).FirstOrDefault() == sub;
        }
        if (Reported.Count < 1000 && Reported.TryAdd(user.Id + "|" + sub, 0))
            store.Write(tx =>
            {
                tx.Audit("System", "Anmeldung abgelehnt", $"{user.Login}: Das Firmenkonto hat eine andere feste Kennung als bei der ersten Anmeldung. "
                    + "Ist es wirklich dieselbe Person, das Konto sperren und wieder aktivieren.");
                return 0;
            });
        return false;
    }

    /// <summary>Wer sich per Windows oder OIDC zum ersten Mal anmeldet, wird als Leser angelegt.</summary>
    private User? AutoCreate(ClaimsPrincipal p, string login)
    {
        if (state.Mode == AuthModes.Local || login.Length == 0) return null;
        var first = !db.Query("SELECT 1 FROM users LIMIT 1", r => 1).Any();
        var initial = cfg["Auth:InitialAdmin"];
        var group = state.Mode == AuthModes.Windows ? cfg["Auth:AdminGroup"] ?? "" : "";
        // «Wer zuerst kommt, wird Administrator» gilt nur bei Windows-Anmeldung am Einzelplatz, wenn das Setup weder Person
        // noch Gruppe festgelegt hat. Bei einem Firmenkonto (OIDC) könnte sonst jede Person des Mandanten die erste sein,
        // und auf einem Server (z. B. im Container, ohne Setup) jede Person der Domäne.
        var desktop = !string.Equals(cfg["Server:Mode"], "Server", StringComparison.OrdinalIgnoreCase);
        var admin = (first && desktop && state.Mode == AuthModes.Windows && string.IsNullOrEmpty(initial) && group.Length == 0) || login.Equals(initial, StringComparison.OrdinalIgnoreCase)
            || (group.Length > 0 && p.IsInRole(group));
        var roles = admin ? Roles.Join([Roles.Admin, Roles.Author, Roles.Reviewer]) : Roles.Reader;
        var display = p.FindFirst("name")?.Value ?? login;
        db.Write(tx =>
        {
            tx.InsertIgnore("users", ["login"], ["login", "display", "roles"], login, display, roles);
            tx.Audit(login, "Benutzer angelegt", $"{login} bei der ersten Anmeldung, Rollen: {roles}");
            return 0;
        });
        return Users.Find(db, login);
    }
}

/// <summary>Bremst das Erraten von Passwörtern: nach 5 Fehlversuchen ist das Konto 5 Minuten gesperrt.</summary>
public sealed class LoginThrottle
{
    private readonly ConcurrentDictionary<string, (int Count, DateTime Until)> _fails = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Fehlversuche je Absender, über alle Namen hinweg. Grosszügig, weil ein ganzes Büro dieselbe Adresse haben kann.</summary>
    public const int SenderLimit = 30;

    /// <summary>Fehlversuche je Konto über alle Absender hinweg. Die enge Grenze (5) gilt je Konto und Absender: So sperrt
    /// jemand von aussen mit fünf falschen Passwörtern nicht die Person aus, die ihr richtiges kennt.</summary>
    public const int AccountLimit = 25;

    /// <summary>Schlüssel für Konto und Absender zusammen.</summary>
    public static string Pair(string name, string sender) => "pair:" + sender + "|" + name;

    /// <summary>
    /// Schlüssel für die Bremse je Konto: der Name aus der Datenbank, wenn es das Konto gibt. Sonst die Eingabe in
    /// einheitlicher Schreibweise (NFKC), damit auch unbekannte Namen nicht je Schreibweise einzeln zählen.
    /// </summary>
    public static string KeyFor(string? stored, string typed) => stored ?? typed.Normalize(System.Text.NormalizationForm.FormKC);

    public bool Blocked(string login, int limit = 5) => _fails.TryGetValue(login, out var f) && f.Count >= limit && f.Until > DateTime.UtcNow;

    public void Fail(string login)
    {
        // Abgelaufene Einträge wegräumen, sonst wächst die Liste mit jedem je probierten Namen.
        if (_fails.Count > 1000)
            foreach (var (key, f) in _fails)
                if (f.Until < DateTime.UtcNow) _fails.TryRemove(key, out _);
        _fails.AddOrUpdate(login, _ => (1, DateTime.UtcNow.AddMinutes(5)),
            (_, f) => (f.Until < DateTime.UtcNow ? 1 : f.Count + 1, DateTime.UtcNow.AddMinutes(5)));
    }

    public void Success(string login) => _fails.TryRemove(login, out _);

    // Falsche Zwei-Faktor-Codes (Passwort stimmte schon): eigener Zähler, der nicht nach 5 Minuten verfällt.
    // Je 5 Fehlversuche wird die Sperre doppelt so lang (5, 10, 20 Minuten …, höchstens 24 Stunden). So lassen sich
    // Codes auch langsam nicht durchprobieren. Nur eine Anmeldung mit richtigem Code setzt ihn zurück.
    private readonly ConcurrentDictionary<string, (int Count, DateTime Until)> _codeFails = new(StringComparer.OrdinalIgnoreCase);
    public const int CodeTries = 5;

    public DateTime? CodeBlockedUntil(string login) =>
        _codeFails.TryGetValue(login, out var f) && f.Until > DateTime.UtcNow ? f.Until : null;

    /// <summary>Zählt einen falschen Code. Gibt das Ende der Sperre zurück, wenn jetzt eine beginnt.</summary>
    public DateTime? CodeFail(string login)
    {
        var f = _codeFails.AddOrUpdate(login, _ => Next(1), (_, old) => Next(old.Count + 1, old.Until));
        return f.Count % CodeTries == 0 ? f.Until : null;

        static (int, DateTime) Next(int count, DateTime until = default)
        {
            if (count % CodeTries != 0) return (count, until);
            var minutes = Math.Min(24 * 60, 5 * Math.Pow(2, Math.Min(count / CodeTries - 1, 20)));
            return (count, DateTime.UtcNow.AddMinutes(minutes));
        }
    }

    public void CodeSuccess(string login) => _codeFails.TryRemove(login, out _);
}

/// <summary>Wer in den letzten 45 Sekunden aktiv war. Nur im Speicher, geht bei einem Neustart verloren.</summary>
public static class Presence
{
    private static readonly ConcurrentDictionary<string, (string Display, DateTime Seen, string Where)> Seen = new(StringComparer.OrdinalIgnoreCase);

    public static void Touch(string login, string display, string? where = null) =>
        Seen.AddOrUpdate(login, _ => (display, DateTime.UtcNow, where ?? ""), (_, old) => (display, DateTime.UtcNow, where ?? old.Where));

    public static IEnumerable<object> Active() => Seen
        .Where(s => s.Value.Seen > DateTime.UtcNow.AddSeconds(-45))
        .OrderBy(s => s.Value.Display)
        .Select(s => new { login = s.Key, display = s.Value.Display, where = s.Value.Where });
}
