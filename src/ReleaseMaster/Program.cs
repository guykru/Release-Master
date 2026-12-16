using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HostFiltering;
using ReleaseMaster.Domain;
using ReleaseMaster;
using ReleaseMaster.Api;
using ReleaseMaster.Auth;
using ReleaseMaster.Setup;

// Zahlen, Daten und Sortierung wie bisher unabhängig von der Spracheinstellung des Servers (z. B. de-CH).
System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = System.Globalization.CultureInfo.InvariantCulture;
System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.InvariantCulture;

// Vom Setup aufgerufen: schreibt die Startkonfiguration und beendet sich.
if (args is ["configure", ..])
    return ConfigureCommand.Run(args[1..], Environment.GetEnvironmentVariable("DataDir") ?? DataDir.Default);

// Prüft die Verbindung zum SQL Server Schritt für Schritt (Installer-Knopf «Verbindung testen», Betrieb).
if (args is ["db-test", ..])
    return DbTestCommand.Run(args[1..], Environment.GetEnvironmentVariable("DataDir") ?? DataDir.Default, Console.Out);

// Übernimmt die lokale Datenbank auf den eingetragenen SQL Server (Dienst vorher anhalten).
if (args is ["db-umzug", ..])
    return DbMoveCommand.Run(args[1..], Environment.GetEnvironmentVariable("DataDir") ?? DataDir.Default, Console.In, Console.Out);

// Notfallzugang, wenn keine zweite administrierende Person mehr bestätigen kann.
// macOS: Befehle, die Daten ändern, laufen unter dem Dienstkonto weiter, auch wenn sie mit sudo gestartet werden.
if (args is ["notfall-admin" or "backup" or "restore", ..])
    DataDir.DropToServiceAccount();

if (args is ["notfall-admin", ..])
    return AdminCommand.Run(args, Environment.GetEnvironmentVariable("DataDir") ?? DataDir.Default, Console.Out);

// Sichern und Wiederherstellen von der Kommandozeile (Umzug, Skripte).
if (args is ["sign-update", ..])
    return ReleaseMaster.Update.SignUpdateCommand.Run(args, Environment.GetEnvironmentVariable(ReleaseMaster.Update.SignUpdateCommand.KeyVariable), Console.Out);

// Vom Setup aufgerufen: Rechte für das Dienstkonto NT SERVICE\ReleaseMaster (Windows).
if (args is ["dienstkonto"])
    return ServiceAccount.Run(Environment.GetEnvironmentVariable("DataDir") ?? DataDir.Default, Console.Out);

// Update-Helfer: installiert mit vollen Rechten, was der Dienst geprüft übergibt, und prüft es selbst noch einmal.
if (args is ["updater"])
    return ReleaseMaster.Update.UpdateHelperCommand.Run(args);

// Zustandsabfrage für den Container (HEALTHCHECK).
if (args is ["healthcheck"])
    return HealthCheck.Run(Environment.GetEnvironmentVariable("DataDir") ?? DataDir.Default, Console.Out);

if (args is ["backup" or "restore", ..])
    return ReleaseMaster.Backup.BackupCommand.Run(args, Environment.GetEnvironmentVariable("DataDir") ?? DataDir.Default, Console.In, Console.Out);

// Als Windows-Dienst ist das Arbeitsverzeichnis System32, deshalb den Inhalt neben der EXE suchen.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Host.UseWindowsService(o => o.ServiceName = "ReleaseMaster");
// Ohne eigene Vorgabe schreibt ASP.NET jede Anfrage ins Protokoll. Das füllt die Datei und nennt Benutzer und Adressen.
if (builder.Configuration["Logging:LogLevel:Microsoft.AspNetCore"] is null)
    builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

var dataDir = builder.Configuration["DataDir"] ?? DataDir.Default;

// Die vom Setup geschriebene config.json: über appsettings.json, unter Umgebungsvariablen und Befehlszeile.
AppConfig.AddTo(builder.Configuration, AppConfig.PathIn(dataDir));
// Geheimnisse aus Dateien (Docker-/Kubernetes-Secrets), z. B. Auth__Oidc__ClientSecret_FILE=/run/secrets/oidc.
SecretFiles.AddTo(builder.Configuration, builder.Configuration);

// Einzelplatz: nur http://127.0.0.1:5080. Server: HTTPS, im Netz erst, wenn die Anmeldung erzwungen wird.
var listen = ListenPlan.Resolve(builder.Configuration, AuthSupport.Available,
    t => OperatingSystem.IsWindows() ? ConfigureCommand.FindInStore(t) : null);

// Schutz gegen DNS-Rebinding: Eine fremde Webseite könnte ihren Namen auf 127.0.0.1 zeigen lassen und so
// im Browser des Benutzers auf den Dienst zugreifen. Deshalb nur Anfragen an bekannte Namen annehmen.
// Für den Serverbetrieb zusammen mit "Urls" auch "AllowedHosts" setzen (mehrere Namen mit ; trennen).
var allowedHosts = builder.Configuration["AllowedHosts"] is { Length: > 0 } configured ? configured : "localhost;127.0.0.1;[::1]";
builder.Services.Configure<HostFilteringOptions>(o => o.AllowedHosts = allowedHosts.Split(';', StringSplitOptions.RemoveEmptyEntries));

builder.WebHost.ConfigureKestrel(o =>
{
    o.AddServerHeader = false;
    o.Limits.MaxRequestBodySize = 1024 * 1024;
    // Ausdrücklich gesetzte Urls haben Vorrang, ausser ein Server ohne Anmeldung würde damit im Netz erreichbar.
    if (!string.IsNullOrEmpty(builder.Configuration["Urls"]) && !listen.UrlsIgnored) return;
    var address = listen.AnyIp ? System.Net.IPAddress.Any : System.Net.IPAddress.Loopback;
    o.Listen(address, listen.Port, l => { if (listen.Certificate is { } cert) l.UseHttps(cert); });
});

DataDir.EnsureProtected(dataDir);
var db = new Db(ReleaseMaster.Data.DbConfig.Load(builder.Configuration, dataDir));
Console.WriteLine($"Datenbank: {db.Settings.Describe()}");
db.Init();
db.UseWal();
if (db.Warning is not null) Console.WriteLine($"Hinweis zur Datenbank: {db.Warning}");
// «Heute» gilt in der Zeitzone aus Einstellungen › Allgemein, nicht in der des Servers (siehe AppClock).
var timeZone = AdminApi.Setting(db, builder.Configuration, AppClock.SettingKey);
if (!AppClock.Use(timeZone)) Console.WriteLine($"Hinweis: Zeitzone «{timeZone}» ist auf diesem System unbekannt, verwendet wird {AppClock.Zone.Id}.");
// Nur für die README-Bilder (tools/screenshots.js) und nur in der Entwicklungsumgebung: ein fester Zeitpunkt, damit die
// Bilder von Tag zu Tag gleich bleiben. Im Betrieb (Production) wird die Einstellung nie gelesen.
if (builder.Environment.IsDevelopment() && builder.Configuration["Screenshots:Now"] is { Length: > 0 } fixedNow
    && DateTimeOffset.TryParse(fixedNow, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var screenshotNow))
{
    AppClock.Shift(screenshotNow - DateTimeOffset.UtcNow);
    Console.WriteLine($"Hinweis: Uhr für Bilder auf {screenshotNow:o} gestellt (nur Entwicklungsumgebung).");
}
// Demo-Modus: Anfragen arbeiten dann mit einer eigenen Datenbank voller erfundener Beispieldaten (siehe DemoMode).
var demo = new DemoMode(db, dataDir);
if (demo.Resume() is { } demoNote) Console.WriteLine(demoNote);
builder.Services.AddSingleton(demo);
// Wer eine Anfrage bearbeitet, bekommt die Datenbank, die gerade gilt. Der Betrieb im Hintergrund (Sicherung, Heat,
// Vorankündigung, Rhythmus, Autopilot, Updates) bekommt unten ausdrücklich die echte.
// Innerhalb einer Anfrage bleibt es dieselbe (DemoMode.For), auch wenn währenddessen umgeschaltet wird.
builder.Services.AddHttpContextAccessor();
builder.Services.AddTransient(sp => sp.GetRequiredService<IHttpContextAccessor>().HttpContext is { } c ? demo.For(c) : demo.Current);
builder.Services.AddTransient<ReleaseMaster.Domain.Mailer>();
// Keine Weiterleitungen: Schlüssel in Kopfzeilen (api-key, x-api-key) gingen sonst an die neue Adresse mit.
builder.Services.AddHttpClient<ReleaseMaster.Domain.Assistant>(c => { c.Timeout = TimeSpan.FromSeconds(90); c.MaxResponseContentBufferSize = 8 * 1024 * 1024; })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
// Komprimiert werden Oberfläche (HTML, Skripte, Stile, SVG) und API-Antworten (JSON). Gegen BREACH (Rückschluss auf
// Geheimnisse aus der Grösse komprimierter Antworten) werden API-Antworten nur für die eigene Oberfläche komprimiert,
// siehe CompressionGuard: Anfragen, die eine fremde Seite auslösen kann, bleiben unkomprimiert.
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.MimeTypes = ["text/html", "text/javascript", "application/javascript", "text/css", "image/svg+xml", "application/json"];
});
// Schlüssel für die Anmelde-Cookies im Datenverzeichnis, damit Anmeldungen einen Neustart überstehen.
var keys = builder.Services.AddDataProtection().SetApplicationName("ReleaseMaster")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")));
if (OperatingSystem.IsWindows()) keys.ProtectKeysWithDpapi(protectToLocalMachine: true);
// In der App geänderte Angaben zur Anmeldung gelten vor denen aus config.json, wie die Anmeldeart selbst.
builder.Configuration.AddInMemoryCollection(db.Query(
    "SELECT key, value FROM settings WHERE key IN ('Auth:AdminGroup','Auth:Oidc:Authority','Auth:Oidc:ClientId') AND value <> ''",
    r => new KeyValuePair<string, string?>(r.GetString(0), r.GetString(1))));
AuthSetup.Add(builder, db);
builder.Services.AddHostedService(sp => ActivatorUtilities.CreateInstance<ReleaseMaster.Backup.BackupScheduler>(sp, db));
builder.Services.AddHttpClient<ReleaseMaster.Domain.HeatClient>(c => { c.Timeout = TimeSpan.FromSeconds(30); c.MaxResponseContentBufferSize = 256 * 1024 * 1024; })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient<ReleaseMaster.Domain.ServiceNowClient>(c => { c.Timeout = TimeSpan.FromSeconds(30); c.MaxResponseContentBufferSize = 256 * 1024 * 1024; })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient<ReleaseMaster.Domain.JiraClient>(c => { c.Timeout = TimeSpan.FromSeconds(30); c.MaxResponseContentBufferSize = 256 * 1024 * 1024; })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
builder.Services.AddTransient<ReleaseMaster.Domain.ItsmClients>();
builder.Services.AddHostedService(sp => ActivatorUtilities.CreateInstance<ReleaseMaster.Domain.HeatScheduler>(sp, db));
builder.Services.AddHostedService(sp => ActivatorUtilities.CreateInstance<ReleaseMaster.Api.AnnounceScheduler>(sp, db,
    new ReleaseMaster.Domain.Mailer(db, sp.GetRequiredService<IConfiguration>())));
builder.Services.AddHostedService(sp => ActivatorUtilities.CreateInstance<ReleaseMaster.Domain.RhythmScheduler>(sp, db));
builder.Services.AddHostedService(sp => ActivatorUtilities.CreateInstance<ReleaseMaster.Api.PilotScheduler>(sp, db));
// Benachrichtigungen per E-Mail und Teams; ohne Weiterleitungen (die Adresse kommt aus den Einstellungen).
builder.Services.AddHttpClient(ReleaseMaster.Domain.Notifier.HttpName, c => c.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton(sp => ActivatorUtilities.CreateInstance<ReleaseMaster.Domain.Notifier>(sp, db));
builder.Services.AddHostedService(sp => sp.GetRequiredService<ReleaseMaster.Domain.Notifier>());
builder.Services.AddSingleton(sp => new ReleaseMaster.Update.UpdateService(db, dataDir, ReleaseMaster.Update.UpdateHttp.Create,
    OperatingSystem.IsWindows() ? new ReleaseMaster.Update.HelperLauncher(dataDir, ReleaseMaster.Update.UpdateHelperPaths.DefaultRoot, ReleaseMaster.Update.HelperLauncher.StartWindowsHelper)
    : OperatingSystem.IsMacOS() ? new ReleaseMaster.Update.HelperLauncher(dataDir, ReleaseMaster.Update.UpdateHelperPaths.DefaultRoot, ReleaseMaster.Update.HelperLauncher.NoTrigger)
    : new ReleaseMaster.Update.UnsupportedUpdateLauncher(),
    new ReleaseMaster.Update.UpdateEnvironment(ReleaseMaster.Update.UpdatePlatform.CurrentOs, ReleaseMaster.Update.UpdatePlatform.CurrentArch,
        typeof(Db).Assembly.GetName().Version?.ToString() ?? "0.0.0",
        ReleaseMaster.Update.UpdateKeys.Trusted(builder.Configuration),
        builder.Configuration["Update:Repository"] is { Length: > 0 } repo ? repo : "guykru/Release-Master"),
    sp.GetRequiredService<IDataProtectionProvider>()));
// Die Suche läuft nur dort, wo es Setups gibt (nicht in den Tests unter Linux).
if (ReleaseMaster.Update.UpdatePlatform.Supported)
    builder.Services.AddHostedService(sp => ActivatorUtilities.CreateInstance<ReleaseMaster.Update.UpdateScheduler>(sp, db));
if (AuthSetup.Mode(builder.Configuration, db) == AuthModes.Local && !Users.Any(db))
{
    // Der Code selbst gehört nicht ins Protokoll: das ist je nach System für mehr Leute lesbar als das Datenverzeichnis.
    AuthSetup.EnsureSetupCode(dataDir);
    Console.WriteLine($"Ersteinrichtung offen. Der Code dafür steht in {Path.Combine(dataDir, "ersteinrichtung.txt")}.");
}

var app = builder.Build();
if (listen.Warning is not null) app.Logger.LogWarning("{Warning}", listen.Warning);
if (OperatingSystem.IsWindows() && listen.Warning?.StartsWith(ListenPlan.KeyAccessDenied, StringComparison.Ordinal) == true)
{
    try
    {
        if (new ReleaseMaster.Update.HelperLauncher(dataDir, ReleaseMaster.Update.UpdateHelperPaths.DefaultRoot, ReleaseMaster.Update.HelperLauncher.StartWindowsHelper)
            .RequestCertificateFix(AppClock.UtcNow))
            app.Logger.LogWarning("Update-Helfer gebeten, das Leserecht auf das HTTPS-Zertifikat nachzutragen.");
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ReleaseMaster.Update.UpdateException)
    {
        app.Logger.LogWarning("Update-Helfer konnte nicht angestossen werden: {Message}", e.Message);
    }
}
if (listen.UrlsIgnored && !string.IsNullOrEmpty(app.Configuration["Urls"]))
    app.Logger.LogWarning("Die Einstellung Urls wird im Servermodus ohne Anmeldung ignoriert.");

// Hinter dem Proxy: nur Anfragen der eingetragenen Proxys, und nur als HTTPS gemeldete (siehe ProxyPlan).
if (listen.Proxy is { } trusted) trusted.UseIn(app);

app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h.XContentTypeOptions = "nosniff";
    h.XFrameOptions = "DENY";
    h["Referrer-Policy"] = "no-referrer";
    // Skripte und Stile nur aus eigenen Dateien; deshalb enthält index.html nichts Eingebettetes.
    h.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    if (ctx.Request.Path.StartsWithSegments("/api")) h.CacheControl = "no-store";
    // Wer die Seite einmal über HTTPS geöffnet hat, soll nie auf HTTP zurückfallen.
    if (ctx.Request.IsHttps) h.StrictTransportSecurity = "max-age=31536000";
    await next();
});
// Schutz gegen fremde Webseiten, die im Browser eines angemeldeten Benutzers Aktionen auslösen (CSRF). Bei der
// Windows-Anmeldung schickt der Browser die Anmeldung auch an fremde Seiten mit, das Cookie allein schützt dort nicht.
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api") && !SameSite.Allowed(ctx.Request))
    {
        ctx.Response.StatusCode = 403;
        await ctx.Response.WriteAsJsonAsync("Die Anfrage kommt von einer fremden Seite und wurde abgelehnt.");
        return;
    }
    await next();
});
app.Use((ctx, next) =>
{
    CompressionGuard.Apply(ctx.Request);
    return next(ctx);
});
app.UseResponseCompression();
// HTML-Seiten mit Versionsstempeln an Skripten und Stilen (siehe AssetStamp). Die Seite selbst fragt der Browser
// jedes Mal nach, die gestempelten Dateien behält er, bis ein Update ihren Inhalt und damit den Stempel ändert.
var stamps = new AssetStamp(app.Environment.WebRootFileProvider);
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path.Value ?? "";
    if (path == "/") path = "/index.html";
    if ((HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method))
        && AssetStamp.Pages.Contains(path, StringComparer.Ordinal) && stamps.Page(path) is { } html)
    {
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-cache";
        if (HttpMethods.IsHead(ctx.Request.Method)) return;
        await ctx.Response.WriteAsync(html);
        return;
    }
    await next();
});
app.UseDefaultFiles();
// Gestempelte Dateien (passender ?v=) ein Jahr behalten; alles andere bei jedem Aufruf nachfragen (wichtig nach einem Update).
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = c => c.Context.Response.Headers.CacheControl =
        stamps.Matches(c.Context.Request.Path.Value ?? "", c.Context.Request.Query["v"]) ? AssetStamp.LongCache : "no-cache",
});

app.UseAuthentication();
app.UseAuthorization();
// Archivierte Releases bleiben unverändert, auf jedem Schreibweg (nach der Anmeldung geprüft, damit Unangemeldete nichts erfahren).
app.Use(async (ctx, next) =>
{
    if (ctx.User.Identity?.IsAuthenticated == true && ReleaseMaster.Api.ArchiveGuard.Reason(demo.For(ctx), ctx.Request.Method, ctx.Request.Path.Value ?? "") is { } locked)
    {
        await ReleaseMaster.Api.Http.Fail(409, locked).ExecuteAsync(ctx);
        return;
    }
    await next();
});
// Im Demo-Modus gesperrt, was echte Dateien oder Systeme beträfe: Sicherung, Updates, Heat einrichten und abfragen.
app.Use(async (ctx, next) =>
{
    if (demo.For(ctx).IsDemo && DemoMode.Blocks(ctx.Request))
    {
        await ReleaseMaster.Api.Http.Fail(409, DemoMode.Blocked).ExecuteAsync(ctx);
        return;
    }
    await next();
});

// Ohne Anmeldung, darum ohne Einzelheiten: bei SQL Server nur, ob die Datenbank antwortet.
app.MapGet("/api/health", (Db d) =>
{
    if (d.Kind == ReleaseMaster.Data.DbKind.SqlServer)
    {
        try { d.Query("SELECT 1", r => r.GetInt64(0)); }
        catch (Exception e) when (e is System.Data.Common.DbException or InvalidOperationException)
        {
            return Results.Json(new { status = "database" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
    return Results.Ok(new { status = "ok", version = typeof(Db).Assembly.GetName().Version?.ToString() });
}).AllowAnonymous();

AuthApi.Map(app, dataDir);
PasswordResetApi.Map(app);
TotpApi.Map(app);
ReleaseApi.Map(app);
EntryApi.Map(app);
EntryFileApi.Map(app);
CockpitApi.Map(app);
ArchiveDeleteApi.Map(app);
MyDayApi.Map(app);
CalendarApi.Map(app);
DistributionApi.Map(app);
GoLiveApi.Map(app);
LiveApi.Map(app);
AuditorApi.Map(app);
AppApi.Map(app);
RolloutApi.Map(app);
InventoryApi.Map(app);
CustomerApi.Map(app);
AutopilotApi.Map(app);
PilotApi.Map(app);
AskApi.Map(app);
AppSuggestApi.Map(app);
ListApi.Map(app);
AssistantApi.Map(app);
TipsApi.Map(app);
AdminApi.Map(app, dataDir);
BackupApi.Map(app, dataDir);
HeatApi.Map(app);
HeatChangesApi.Map(app);
CustomerViewApi.Map(app);
UpdateApi.Map(app);
DemoApi.Map(app);
FirstStepsApi.Map(app);
ClientErrorApi.Map(app);
CalendarFeedApi.Map(app);
KpiApi.Map(app);
// Probe-Nachricht an Teams mit der gespeicherten Adresse (Einstellungen › Benachrichtigungen).
app.MapPost("/api/notify/teams-test", async (Db d, IConfiguration cfg, ReleaseMaster.Domain.Notifier n) =>
    ReleaseMaster.Domain.Notify.TeamsUrl(d, cfg) is not { } url ? Http.Fail(400, "Zuerst die Teams-Adresse eintragen und speichern.")
    : await n.TestTeams(url) is { } problem ? Http.Fail(502, problem) : Results.Ok()).RequireAuthorization(Roles.Admin);

// Zu lange Suchbegriffe kürzen statt die Suche abzuschalten (sonst erschienen die neuesten Einträge als Treffer).
static string Short(string? q) { var s = (q ?? "").Trim(); return s.Length > 200 ? s[..200] : s; }

// Neueste zuerst, 200 je Abruf. «before» blättert zu älteren, «q» sucht in Benutzer, Ereignis und Detail.
app.MapGet("/api/audit", (long? before, string? q, Db d) => d.Query(
    "SELECT id, ts, user, action, detail, hash FROM audit WHERE ($a=0 OR id<$a) AND ($b='' OR lower(user||' '||action||' '||detail) LIKE lower($c) ESCAPE '!') ORDER BY id DESC LIMIT 200",
    r => new AuditDto(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)),
    before ?? 0, Short(q), "%" + ReleaseMaster.Data.SqlDialect.LikeLiteral(Short(q)) + "%"))
    .RequireAuthorization(AuthSetup.AuditPolicy);

// Rechnet die Kette des Audit-Trails nach und meldet den ersten Eintrag, der nicht mehr stimmt.
app.MapGet("/api/audit/verify", (Db d) => d.VerifyAudit()).RequireAuthorization(AuthSetup.AuditPolicy);

app.Run();
return 0;

/// <summary>Grenzen für Eingaben. Die Kategorien müssen zur Auswahl in wwwroot/js/01-grundlagen.js passen.</summary>
public static class Limits
{
    public const int Name = 200, Title = 300, Text = 4000, Reference = 200, CabReason = 1000, TestHint = 1000;
    public static readonly string[] Categories = ["Neu", "Fehlerbehebung", "Sicherheit", "Breaking Change"];

    /// <summary>Der Hash der importierten Datei kommt vom Browser. In den Audit-Trail gelangt nur, was wie ein SHA-256 aussieht.</summary>
    public static string Sha256(string? hash) =>
        hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit) ? hash : "nicht angegeben";

    public static string? Check(EntryIn e)
    {
        if (e.Category is not null && !Categories.Contains(e.Category)) return "Unbekannte Kategorie";
        if (e.Title?.Length > Title) return $"Titel ist länger als {Title} Zeichen";
        if (e.Description?.Length > Text) return $"Beschreibung ist länger als {Text} Zeichen";
        if (e.Impact?.Length > Text) return $"Auswirkung ist länger als {Text} Zeichen";
        if (e.Reference?.Length > Reference) return $"Referenz ist länger als {Reference} Zeichen";
        if (e.Owner?.Length > Reference) return $"Verantwortlich ist länger als {Reference} Zeichen";
        if (e.TestEvidence?.Length > Text) return $"Testnachweis ist länger als {Text} Zeichen";
        if (e.TextBusiness?.Length > Text) return $"Fachtext ist länger als {Text} Zeichen";
        if (e.TextTech?.Length > Text) return $"Technischer Text ist länger als {Text} Zeichen";
        if (e.TextMgmt?.Length > Text) return $"Management-Text ist länger als {Text} Zeichen";
        if (e.TestHint?.Length > TestHint) return $"Testhinweis ist länger als {TestHint} Zeichen";
        if (e.CabException?.Length > CabReason) return $"Begründung für die Ausnahme ohne CAB ist länger als {CabReason} Zeichen";
        if (!string.IsNullOrEmpty(e.ImpactLevel) && !Risk.ImpactLevels.Contains(e.ImpactLevel)) return "Unbekannte Auswirkung";
        if (!string.IsNullOrEmpty(e.Downtime) && !Risk.Downtimes.Contains(e.Downtime)) return "Unbekannte Unterbrechung";
        if (!string.IsNullOrEmpty(e.Rollback) && !Risk.Rollbacks.Contains(e.Rollback)) return "Unbekannte Rollback-Angabe";
        return null;
    }
}

/// <summary>Ändernde Anfragen nur von der eigenen Oberfläche. Programme ohne Browser senden keinen der beiden Köpfe.</summary>
/// <summary>
/// Schutz vor BREACH: API-Antworten werden nur komprimiert, wenn der Browser meldet, dass die eigene Oberfläche fragt
/// (Sec-Fetch-Site: same-origin). Eine fremde Seite kann zwar GET-Anfragen auslösen (bei Windows-Anmeldung samt
/// Anmeldung), bekommt dann aber nur unkomprimierte Antworten, deren Grösse nichts über Geheimnisse verrät.
/// </summary>
public static class CompressionGuard
{
    public static void Apply(HttpRequest r)
    {
        if (r.Path.StartsWithSegments("/api") && r.Headers["Sec-Fetch-Site"].ToString() != "same-origin")
            r.Headers.Remove("Accept-Encoding");
    }
}

public static class SameSite
{
    public static bool Allowed(HttpRequest r)
    {
        if (HttpMethods.IsGet(r.Method) || HttpMethods.IsHead(r.Method) || HttpMethods.IsOptions(r.Method)) return true;
        var site = r.Headers["Sec-Fetch-Site"].ToString();
        if (site.Length > 0) return site is "same-origin" or "none";
        var origin = r.Headers.Origin.ToString();
        if (origin.Length == 0) return true;
        return Uri.TryCreate(origin, UriKind.Absolute, out var o)
            && string.Equals(o.Authority, r.Host.Value, StringComparison.OrdinalIgnoreCase);
    }
}

public record ReleaseIn(string? Name, string? Customer, string? Planned, long[]? AppIds = null);
public record EntryIn(string? Category, string? Title, string? Description, string? Impact, string? Reference,
    string? Owner = null, string? TestEvidence = null, string? Rollback = null, string? ImpactLevel = null, string? Downtime = null,
    string? TextBusiness = null, string? TextTech = null, long? Rev = null, string? TextMgmt = null,
    // Begründung, warum der Eintrag ohne CAB-Freigabe ins Release darf. null: unverändert; leer: keine Ausnahme.
    string? CabException = null,
    // Speziell zu testen, mit Hinweis was genau. null: unverändert.
    bool? SpecialTest = null, string? TestHint = null,
    // true: wer im Eintragsformular speichert, bestätigt damit den Vorschlag des Autopiloten.
    bool? Confirm = null);
record AuditDto(long Id, string Ts, string User, string Action, string Detail, string Hash);

/// <summary>Sichtbar für die Tests.</summary>
public partial class Program;
