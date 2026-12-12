using System.Security.Cryptography;
using System.Text;
using ReleaseMaster.Auth;
using ReleaseMaster.Setup;

namespace ReleaseMaster.Api;

public sealed record SetupCheckIn(string? Code);

/// <summary>
/// Geführte Ersteinrichtung im Servermodus (vor allem im Container): Code, Adresse, Anmeldeart, Datenbank, erster
/// Administrator. Alles hinter dem Code aus ersteinrichtung.txt. Werte aus Umgebung oder config.json gelten zuerst und
/// lassen sich hier nicht ändern; Geheimnisse (Client-Secret, DB-Passwort) kommen nie über den Browser.
/// </summary>
public static class SetupWizard
{
    /// <summary>Wer die Ersteinrichtung abschliesst, ohne dass ein eigener Benutzer entsteht (Firmenkonto, Windows).</summary>
    public const string AuditUser = "Ersteinrichtung";

    /// <summary>
    /// Die Ersteinrichtung ist offen, solange eigene Benutzer gelten (laufend und gespeichert) und es noch keinen gibt.
    /// Wurde im Assistenten eine andere Anmeldeart gewählt, ist sie bis zum Neustart zu, auch ohne Benutzer.
    /// </summary>
    public static bool Open(Db db, IConfiguration cfg, AuthState state) =>
        state.Mode == AuthModes.Local && AuthSetup.Mode(cfg, db) == AuthModes.Local && !Users.Any(db);

    /// <summary>Prüft den Code. Am Einzelplatz vom selben Rechner braucht es keinen. Fehlversuche werden je Absender gebremst.</summary>
    public static IResult? CodeProblem(HttpContext ctx, IConfiguration cfg, string dataDir, string? code, LoginThrottle throttle)
    {
        if (AuthSetup.TrustedLocal(ctx, cfg)) return null;
        var sender = "setup:" + ctx.Connection.RemoteIpAddress;
        if (throttle.Blocked(sender)) return Http.Fail(429, "Zu viele Fehlversuche. Bitte in 5 Minuten erneut versuchen.");
        // Nur Hex-Ziffern zählen: Aus Chat oder Mail kopiert, hängen oft unsichtbare Zeichen (z. B. Zero-Width-Space) daran.
        var given = Encoding.UTF8.GetBytes(new string((code ?? "").ToUpperInvariant().Where(char.IsAsciiHexDigit).ToArray()));
        if (!CryptographicOperations.FixedTimeEquals(given, Encoding.UTF8.GetBytes(AuthSetup.EnsureSetupCode(dataDir))))
        {
            throttle.Fail(sender);
            return Http.Fail(403, "Der Code für die Ersteinrichtung stimmt nicht. Er steht in der Datei ersteinrichtung.txt im Datenverzeichnis.");
        }
        throttle.Success(sender);
        return null;
    }

    /// <summary>Ein Wert aus Umgebung oder config.json steht fest. Leere Werte zählen nicht.</summary>
    private static bool Fixed(IConfiguration cfg, string key) => !string.IsNullOrEmpty(cfg[key]);

    public static bool InContainer => Update.UpdatePlatform.InContainer;

    /// <summary>Nach dem Wechsel der Anmeldeart selbst neu starten: nur im Container (Neustart durch Docker).
    /// Setup:AutoRestart=false schaltet das ab, z. B. ohne «restart:» in der compose-Datei.</summary>
    public static bool AutoRestart(IConfiguration cfg) => InContainer && !string.Equals(cfg["Setup:AutoRestart"], "false", StringComparison.OrdinalIgnoreCase);

    /// <summary>Was für eine Anmeldeart fehlt, das sich nicht im Browser nachtragen lässt (null: möglich).</summary>
    public static string? ModeProblem(string mode, IConfiguration cfg, string? authority = null, string? clientId = null)
    {
        var initial = cfg["Auth:InitialAdmin"] ?? "";
        if (mode == AuthModes.Oidc)
        {
            if (string.IsNullOrEmpty(cfg["Auth:Oidc:ClientSecret"]))
                return "Das Client-Secret fehlt. Es kommt als Datei (Docker-Secret), nie über den Browser: Auth__Oidc__ClientSecret_FILE=/run/secrets/oidc_client_secret.";
            if (initial.Length == 0)
                return "Der erste Administrator fehlt: Auth__InitialAdmin mit dem Anmeldenamen wie im Firmenkonto setzen. Sonst wäre nach dem Neustart niemand Administrator.";
            if (authority is not null && !(Uri.TryCreate(authority, UriKind.Absolute, out var a) && a.Scheme == "https"))
                return "Die Adresse (Authority) des Firmenkontos muss mit https:// beginnen.";
            if (clientId is not null && clientId.Trim().Length == 0) return "Die Client-ID fehlt.";
            return null;
        }
        if (mode == AuthModes.Windows)
        {
            if (!OperatingSystem.IsWindows() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KRB5_KTNAME")))
                return "Für die Windows-Anmeldung braucht der Container eine Keytab (KRB5_KTNAME) und ein Dienstkonto im AD. Anleitung: docs/DOCKER.md.";
            // Im Container liest Release Master keine AD-Gruppen; dort zählt nur der ausdrücklich benannte Administrator.
            if (initial.Length == 0 && (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(cfg["Auth:AdminGroup"])))
                return "Der erste Administrator fehlt: Auth__InitialAdmin mit dem Windows-Anmeldenamen setzen (z. B. FIRMA\\g.muster).";
            return null;
        }
        return null;
    }

    /// <summary>Prüft eine Adresse für Links (General:BaseUrl). null: in Ordnung.</summary>
    public static string? BaseUrlProblem(string url) =>
        url.Length > Limits.Reference ? "Die Adresse ist zu lang."
        : Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Query.Length == 0 && u.Fragment.Length == 0 ? null
        : "Die Adresse muss mit https:// (oder http://) beginnen, z. B. https://rm.firma.ch.";

    public static void Map(WebApplication app, string dataDir)
    {
        var state = app.Services.GetRequiredService<AuthState>();

        // Erst mit dem richtigen Code zeigt der Assistent, was schon feststeht. Ohne Code verrät er nichts über den Server.
        app.MapPost("/api/setup/check", (SetupCheckIn input, HttpContext ctx, DemoMode demo, IConfiguration cfg, LoginThrottle throttle) =>
        {
            var db = demo.Real;
            if (!Open(db, cfg, state)) return Http.Fail(409, "Die Ersteinrichtung ist bereits abgeschlossen.");
            if (CodeProblem(ctx, cfg, dataDir, input.Code, throttle) is { } fail) return fail;
            var detected = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
            var server = string.Equals(cfg["Server:Mode"], "Server", StringComparison.OrdinalIgnoreCase);
            return Results.Ok(new
            {
                baseUrl = new { value = cfg["General:BaseUrl"] ?? "", locked = Fixed(cfg, "General:BaseUrl"), detected, https = ctx.Request.IsHttps },
                behindProxy = server && ProxyPlan.Enabled(cfg),
                container = InContainer, autoRestart = AutoRestart(cfg),
                auth = new
                {
                    mode = state.Mode,
                    locked = Fixed(cfg, "Auth:Mode"),
                    oidcAuthority = cfg["Auth:Oidc:Authority"] ?? "", oidcAuthorityLocked = Fixed(cfg, "Auth:Oidc:Authority"),
                    oidcClientId = cfg["Auth:Oidc:ClientId"] ?? "", oidcClientIdLocked = Fixed(cfg, "Auth:Oidc:ClientId"),
                    oidcSecret = Fixed(cfg, "Auth:Oidc:ClientSecret"),
                    initialAdmin = cfg["Auth:InitialAdmin"] ?? "",
                    problems = new Dictionary<string, string?>
                    {
                        [AuthModes.Oidc] = ModeProblem(AuthModes.Oidc, cfg),
                        [AuthModes.Windows] = ModeProblem(AuthModes.Windows, cfg),
                    },
                },
                db = new { kind = db.Settings.Kind.ToString(), text = db.Settings.Describe() },
            });
        }).AllowAnonymous();
    }

    /// <summary>
    /// Abschluss mit Firmenkonto oder Windows: Es entsteht kein Benutzer; die Anmeldeart gilt ab dem Neustart, und der
    /// erste Administrator ist Auth:InitialAdmin. false, wenn die Einrichtung inzwischen abgeschlossen ist.
    /// </summary>
    public static bool StoreOtherMode(Db db, IConfiguration cfg, string mode, string? authority, string? clientId, string? baseUrl) =>
        db.Write(tx =>
        {
            // Prüfung und Speichern in einem Schritt, wie beim ersten Administrator.
            if (tx.Scalar("SELECT 1 FROM users LIMIT 1") is not null) return false;
            if (tx.Scalar("SELECT value FROM settings WHERE key='Auth:Mode'") is string stored && stored != AuthModes.Local) return false;
            Set(tx, "Auth:Mode", mode);
            if (mode == AuthModes.Oidc)
            {
                if (!Fixed(cfg, "Auth:Oidc:Authority") && authority is not null) Set(tx, "Auth:Oidc:Authority", authority.Trim());
                if (!Fixed(cfg, "Auth:Oidc:ClientId") && clientId is not null) Set(tx, "Auth:Oidc:ClientId", clientId.Trim());
            }
            StoreBaseUrl(tx, cfg, baseUrl);
            tx.Audit(AuditUser, "Ersteinrichtung", $"Anmeldeart {mode}, erster Administrator {cfg["Auth:InitialAdmin"]}, gilt ab dem Neustart");
            return true;
        });

    /// <summary>Die Adresse nur speichern, wenn sie nicht schon von aussen feststeht.</summary>
    public static void StoreBaseUrl(Db.Tx tx, IConfiguration cfg, string? baseUrl)
    {
        if (Fixed(cfg, "General:BaseUrl") || string.IsNullOrWhiteSpace(baseUrl)) return;
        Set(tx, "General:BaseUrl", baseUrl.Trim().TrimEnd('/'));
    }

    private static void Set(Db.Tx tx, string key, string value)
    {
        tx.SetSetting(key, value);
        tx.Audit(AuditUser, "Einstellung geändert", $"{key} = {value}");
    }

    /// <summary>Im Container beendet sich der Dienst nach der Antwort; «restart: unless-stopped» startet ihn neu.</summary>
    public static void RestartSoon(IHostApplicationLifetime life) =>
        _ = Task.Run(async () => { await Task.Delay(TimeSpan.FromSeconds(1)); life.StopApplication(); });
}
