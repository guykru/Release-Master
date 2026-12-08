using Microsoft.Data.Sqlite;
using ReleaseMaster;

// Als Windows-Dienst ist das Arbeitsverzeichnis System32, deshalb den Inhalt neben der EXE suchen.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Host.UseWindowsService(o => o.ServiceName = "ReleaseMaster");

// Standard: nur lokal erreichbar. Für den Serverbetrieb in appsettings.json ("Urls") anpassen.
if (string.IsNullOrEmpty(builder.Configuration["Urls"]))
    builder.WebHost.UseUrls("http://127.0.0.1:5080");

var dataDir = builder.Configuration["DataDir"]
    ?? (OperatingSystem.IsMacOS()
        ? "/Library/Application Support/ReleaseMaster"
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ReleaseMaster"));
Directory.CreateDirectory(dataDir);
var db = new Db(Path.Combine(dataDir, "releasemaster.db"));
db.Init();
builder.Services.AddSingleton(db);

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();

// Platzhalter, bis die Anmeldung (SSO) eingebaut ist.
const string User = "lokal";

app.MapGet("/api/health", () => Results.Ok(new { status = "ok", version = typeof(Db).Assembly.GetName().Version?.ToString() }));

app.MapGet("/api/releases", (Db d) => d.Query(
    "SELECT id, name, customer, version, status, planned FROM releases ORDER BY id DESC",
    r => new ReleaseDto(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5))));

app.MapPost("/api/releases", (ReleaseIn input, Db d) =>
{
    if (string.IsNullOrWhiteSpace(input.Name)) return Results.BadRequest("Name fehlt");
    var id = d.Insert("INSERT INTO releases(name, customer, version, status, planned) VALUES($a,$b,'v0.1','Entwurf',$c)",
        input.Name.Trim(), input.Customer ?? "", input.Planned ?? "");
    d.Audit(User, "Release erstellt", $"#{id} {input.Name.Trim()}");
    return Results.Ok(new { id });
});

app.MapGet("/api/releases/{id:long}/entries", (long id, Db d) => d.Query(
    "SELECT id, category, title, description, impact, reference FROM entries WHERE release_id=$a ORDER BY id",
    r => new EntryDto(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)), id));

app.MapPost("/api/releases/{id:long}/entries", (long id, EntryIn e, Db d) =>
{
    var eid = d.Insert("INSERT INTO entries(release_id, category, title, description, impact, reference) VALUES($a,$b,$c,$d,$e,$f)",
        id, e.Category ?? "Neu", e.Title ?? "", e.Description ?? "", e.Impact ?? "", e.Reference ?? "");
    d.Audit(User, "Eintrag hinzugefügt", $"Release #{id}, Eintrag #{eid}");
    return Results.Ok(new { id = eid });
});

app.MapPut("/api/entries/{id:long}", (long id, EntryIn e, Db d) =>
{
    var n = d.Exec("UPDATE entries SET category=$a, title=$b, description=$c, impact=$d, reference=$e WHERE id=$f",
        e.Category ?? "Neu", e.Title ?? "", e.Description ?? "", e.Impact ?? "", e.Reference ?? "", id);
    if (n == 0) return Results.NotFound();
    d.Audit(User, "Eintrag geändert", $"Eintrag #{id}");
    return Results.Ok();
});

app.MapDelete("/api/entries/{id:long}", (long id, Db d) =>
{
    var n = d.Exec("DELETE FROM entries WHERE id=$a", id);
    if (n == 0) return Results.NotFound();
    d.Audit(User, "Eintrag entfernt", $"Eintrag #{id}");
    return Results.Ok();
});

app.MapGet("/api/audit", (Db d) => d.Query(
    "SELECT id, ts, user, action, detail, hash FROM audit ORDER BY id DESC LIMIT 200",
    r => new AuditDto(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5))));

app.Run();

record ReleaseDto(long Id, string Name, string Customer, string Version, string Status, string Planned);
record ReleaseIn(string? Name, string? Customer, string? Planned);
record EntryDto(long Id, string Category, string Title, string Description, string Impact, string Reference);
record EntryIn(string? Category, string? Title, string? Description, string? Impact, string? Reference);
record AuditDto(long Id, string Ts, string User, string Action, string Detail, string Hash);
