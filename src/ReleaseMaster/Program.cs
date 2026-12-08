using Microsoft.AspNetCore.HostFiltering;
using ReleaseMaster;
using ReleaseMaster.Setup;

// Vom Setup aufgerufen: schreibt die Startkonfiguration und beendet sich.
if (args is ["configure", ..])
    return ConfigureCommand.Run(args[1..], Environment.GetEnvironmentVariable("DataDir") ?? DataDir.Default);

// Als Windows-Dienst ist das Arbeitsverzeichnis System32, deshalb den Inhalt neben der EXE suchen.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Host.UseWindowsService(o => o.ServiceName = "ReleaseMaster");

var dataDir = builder.Configuration["DataDir"] ?? DataDir.Default;

// Die vom Setup geschriebene config.json gilt als Startwert; Umgebungsvariablen und Befehlszeile gehen vor.
var envIndex = builder.Configuration.Sources.ToList().FindIndex(src => src is Microsoft.Extensions.Configuration.EnvironmentVariables.EnvironmentVariablesConfigurationSource);
var jsonSource = new Microsoft.Extensions.Configuration.Json.JsonConfigurationSource
{
    Path = AppConfig.PathIn(dataDir), Optional = true, ReloadOnChange = false,
    FileProvider = null,
};
jsonSource.ResolveFileProvider();
builder.Configuration.Sources.Insert(envIndex < 0 ? builder.Configuration.Sources.Count : envIndex, jsonSource);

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
    // Ausdrücklich gesetzte Urls (z. B. ASPNETCORE_URLS) haben Vorrang vor dem Plan.
    if (!string.IsNullOrEmpty(builder.Configuration["Urls"])) return;
    var address = listen.AnyIp ? System.Net.IPAddress.Any : System.Net.IPAddress.Loopback;
    o.Listen(address, listen.Port, l => { if (listen.Certificate is { } cert) l.UseHttps(cert); });
});

DataDir.EnsureProtected(dataDir);
var db = new Db(Path.Combine(dataDir, "releasemaster.db"));
db.Init();
builder.Services.AddSingleton(db);

var app = builder.Build();
if (listen.Warning is not null) app.Logger.LogWarning("{Warning}", listen.Warning);

app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h.XContentTypeOptions = "nosniff";
    h.XFrameOptions = "DENY";
    h["Referrer-Policy"] = "no-referrer";
    // Skripte und Stile nur aus eigenen Dateien; deshalb enthält index.html nichts Eingebettetes.
    h.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    if (ctx.Request.Path.StartsWithSegments("/api")) h.CacheControl = "no-store";
    await next();
});
app.UseDefaultFiles();
// Der Browser fragt bei jedem Aufruf nach, ob sich die Oberfläche geändert hat (wichtig nach einem Update).
app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache" });

// Platzhalter, bis die Anmeldung (SSO) eingebaut ist.
const string User = "lokal";

app.MapGet("/api/health", () => Results.Ok(new { status = "ok", version = typeof(Db).Assembly.GetName().Version?.ToString() }));

app.MapGet("/api/releases", (Db d) => d.Query(
    "SELECT id, name, customer, version, status, planned FROM releases ORDER BY id DESC",
    r => new ReleaseDto(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5))));

app.MapPost("/api/releases", (ReleaseIn input, Db d) =>
{
    var name = input.Name?.Trim() ?? "";
    var customer = input.Customer?.Trim() ?? "";
    var planned = input.Planned ?? "";
    if (name.Length == 0) return Results.BadRequest("Name fehlt");
    if (name.Length > Limits.Name) return Results.BadRequest($"Name ist länger als {Limits.Name} Zeichen");
    if (customer.Length > Limits.Name) return Results.BadRequest($"Kunde ist länger als {Limits.Name} Zeichen");
    if (planned.Length > 0 && !DateOnly.TryParseExact(planned, "yyyy-MM-dd", out _))
        return Results.BadRequest("Einführung muss ein Datum im Format JJJJ-MM-TT sein");

    var id = d.Write(tx =>
    {
        var rid = tx.Insert("INSERT INTO releases(name, customer, version, status, planned) VALUES($a,$b,'v0.1','Entwurf',$c)",
            name, customer, planned);
        tx.Audit(User, "Release erstellt", $"#{rid} {name}");
        return rid;
    });
    return Results.Ok(new { id });
});

app.MapGet("/api/releases/{id:long}/entries", (long id, Db d) =>
{
    if (d.Query("SELECT 1 FROM releases WHERE id=$a", r => 1, id).Count == 0) return Results.NotFound();
    return Results.Ok(d.Query(
        "SELECT id, category, title, description, impact, reference FROM entries WHERE release_id=$a ORDER BY id",
        r => new EntryDto(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)), id));
});

app.MapPost("/api/releases/{id:long}/entries", (long id, EntryIn e, Db d) =>
{
    if (Limits.Check(e) is { } error) return Results.BadRequest(error);
    var eid = d.Write(tx =>
    {
        if (tx.Scalar("SELECT 1 FROM releases WHERE id=$a", id) is null) return (long?)null;
        var eid = tx.Insert("INSERT INTO entries(release_id, category, title, description, impact, reference) VALUES($a,$b,$c,$d,$e,$f)",
            id, e.Category ?? Limits.Categories[0], e.Title ?? "", e.Description ?? "", e.Impact ?? "", e.Reference ?? "");
        tx.Audit(User, "Eintrag hinzugefügt", $"Release #{id}, Eintrag #{eid}");
        return eid;
    });
    return eid is null ? Results.NotFound() : Results.Ok(new { id = eid });
});

app.MapPut("/api/entries/{id:long}", (long id, EntryIn e, Db d) =>
{
    if (Limits.Check(e) is { } error) return Results.BadRequest(error);
    var found = d.Write(tx =>
    {
        var n = tx.Exec("UPDATE entries SET category=$a, title=$b, description=$c, impact=$d, reference=$e WHERE id=$f",
            e.Category ?? Limits.Categories[0], e.Title ?? "", e.Description ?? "", e.Impact ?? "", e.Reference ?? "", id);
        if (n > 0) tx.Audit(User, "Eintrag geändert", $"Eintrag #{id}");
        return n > 0;
    });
    return found ? Results.Ok() : Results.NotFound();
});

app.MapDelete("/api/entries/{id:long}", (long id, Db d) =>
{
    var found = d.Write(tx =>
    {
        var n = tx.Exec("DELETE FROM entries WHERE id=$a", id);
        if (n > 0) tx.Audit(User, "Eintrag entfernt", $"Eintrag #{id}");
        return n > 0;
    });
    return found ? Results.Ok() : Results.NotFound();
});

app.MapGet("/api/audit", (Db d) => d.Query(
    "SELECT id, ts, user, action, detail, hash FROM audit ORDER BY id DESC LIMIT 200",
    r => new AuditDto(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5))));

// Rechnet die Kette des Audit-Trails nach und meldet den ersten Eintrag, der nicht mehr stimmt.
app.MapGet("/api/audit/verify", (Db d) => d.VerifyAudit());

app.Run();
return 0;

/// <summary>Grenzen für Eingaben. Die Kategorien müssen zur Auswahl in wwwroot/app.js passen.</summary>
static class Limits
{
    public const int Name = 200, Title = 300, Text = 4000, Reference = 200;
    public static readonly string[] Categories = ["Neu", "Fehlerbehebung", "Sicherheit", "Breaking Change"];

    public static string? Check(EntryIn e)
    {
        if (e.Category is not null && !Categories.Contains(e.Category)) return "Unbekannte Kategorie";
        if (e.Title?.Length > Title) return $"Titel ist länger als {Title} Zeichen";
        if (e.Description?.Length > Text) return $"Beschreibung ist länger als {Text} Zeichen";
        if (e.Impact?.Length > Text) return $"Auswirkung ist länger als {Text} Zeichen";
        if (e.Reference?.Length > Reference) return $"Referenz ist länger als {Reference} Zeichen";
        return null;
    }
}

record ReleaseDto(long Id, string Name, string Customer, string Version, string Status, string Planned);
record ReleaseIn(string? Name, string? Customer, string? Planned);
record EntryDto(long Id, string Category, string Title, string Description, string Impact, string Reference);
record EntryIn(string? Category, string? Title, string? Description, string? Impact, string? Reference);
record AuditDto(long Id, string Ts, string User, string Action, string Detail, string Hash);

/// <summary>Sichtbar für die Tests.</summary>
public partial class Program;
