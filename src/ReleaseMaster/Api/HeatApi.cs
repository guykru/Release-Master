using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record HeatIn(string? Variant, string? Host, string? ApiKey, bool? RemoveKey, int? IntervalMinutes, string? ApprovedStatuses,
    string? User = null, string? Auth = null, string? Project = null);
public sealed record HeatTestIn(string? Variant, string? Host, string? ApiKey, string? User = null, string? Auth = null, string? Project = null);
public sealed record ItsmToolIn(string? Tool, string? DisplayName, ItsmColumnsIn? Columns);
public sealed record ItsmColumnsIn(string? Number, string? Status, string? Subject, string? Kind);

/// <summary>Ticket-System (früher «Heat-Anbindung»): Tool wählen, direkte Anbindung einrichten, Verbindungstest, Abgleich
/// und Import eines Exports. Nur Administratoren. Die Adressen /api/heat/… bleiben, damit nichts bricht.</summary>
public static class HeatApi
{
    private static string Clean(string? v, int max) { v = (v ?? "").Trim(); return v.Length > max ? v[..max] : v; }

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/heat", (Db db, IDataProtectionProvider dp) =>
        {
            var s = HeatSettings.Load(db, dp);
            var choice = ItsmTools.Load(db);
            var runs = db.Query("SELECT ts, source, ok, count, message FROM heat_runs ORDER BY id DESC LIMIT 10",
                r => new { ts = r.GetString(0), source = r.GetString(1), ok = r.GetInt64(2) == 1, count = r.GetInt64(3), message = r.GetString(4) });
            var state = HeatState.Load(db);
            return new
            {
                tool = choice.Tool.Id, toolName = choice.Tool.Name, displayName = choice.DisplayName, customName = choice.CustomName,
                columns = new { number = choice.Columns.Number, status = choice.Columns.Status, subject = choice.Columns.Subject, kind = choice.Columns.Kind },
                tools = ItsmTools.All.Select(t => new { id = t.Id, name = t.Name, api = t.Api.Length > 0, exportHelp = t.ExportHelp, examples = t.Examples, defaultApproved = t.DefaultApproved }),
                apiTool = s.ApiTool, configured = s.Configured,
                variant = s.Variant, host = s.Host, hasKey = s.ApiKey is not null, keyUnreadable = s.KeyUnreadable,
                user = s.User, auth = s.Auth, project = s.Project,
                intervalMinutes = s.IntervalMinutes, approvedStatuses = string.Join(", ", s.ApprovedStatuses),
                active = state.Active, changes = state.Status.Count, dataAt = state.DataAt?.ToString("o"), source = state.Source, runs,
                exportChanges = Convert.ToInt64(db.Query("SELECT COUNT(*) FROM heat_changes WHERE source='Export'", r => r.GetInt64(0)).Single()),
                incidents = Convert.ToInt64(db.Query("SELECT COUNT(*) FROM heat_incidents", r => r.GetInt64(0)).Single()),
                problems = Convert.ToInt64(db.Query("SELECT COUNT(*) FROM heat_problems", r => r.GetInt64(0)).Single()),
            };
        }).RequireAuthorization(Roles.Admin);

        // Tool wählen, Anzeigename und (bei «Anderes Tool») Spaltenzuordnung. Gespeicherte Tickets bleiben, wie sie sind.
        app.MapPut("/api/heat/tool", (ItsmToolIn input, ClaimsPrincipal u, Db db, IDataProtectionProvider dp) =>
        {
            var cur = ItsmTools.Load(db);
            var id = input.Tool ?? cur.Tool.Id;
            if (!ItsmTools.Exists(id)) return Http.Fail(400, "Unbekanntes Tool.");
            var tool = ItsmTools.Get(id);
            var name = input.DisplayName is null ? cur.CustomName : Clean(input.DisplayName, 60);
            if (name.Any(char.IsControl)) return Http.Fail(400, "Der Anzeigename ist ungültig.");
            var cols = input.Columns is { } c ? new ItsmColumns(Clean(c.Number, 100), Clean(c.Status, 100), Clean(c.Subject, 100), Clean(c.Kind, 100)) : cur.Columns;
            if (new[] { cols.Number, cols.Status, cols.Subject, cols.Kind }.Any(x => x.Any(char.IsControl))) return Http.Fail(400, "Ein Spaltenname ist ungültig.");
            var s = HeatSettings.Load(db, dp);
            db.Write(tx =>
            {
                tx.SetSetting(ItsmTools.KeyTool, tool.Id);
                tx.SetSetting(ItsmTools.KeyName, name);
                tx.SetSetting(ItsmTools.KeyColumns, ItsmTools.ColumnsJson(cols));
                // Galten bisher die Vorgaben des alten Tools als genehmigt, gelten jetzt die des neuen.
                if (tool.Id != cur.Tool.Id && string.Join(", ", s.ApprovedStatuses) == string.Join(", ", HeatSettings.ParseStatuses(cur.Tool.DefaultApproved)))
                    tx.SetSetting(HeatSettings.KeyApproved, string.Join(", ", HeatSettings.ParseStatuses(tool.DefaultApproved)));
                tx.Audit(u.Login(), "Ticket-System gewählt", tool.Name + (name.Length > 0 ? $", angezeigt als «{name}»" : "")
                    + (tool.Id == ItsmTools.Other ? $", Spalten Nummer «{cols.Number}», Status «{cols.Status}», Betreff «{cols.Subject}»" + (cols.Kind.Length > 0 ? $", Art «{cols.Kind}»" : "") : "")
                    + (tool.Id != cur.Tool.Id ? $" (vorher {cur.Tool.Name})" : ""));
                return 0;
            });
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        app.MapPut("/api/heat", (HeatIn input, ClaimsPrincipal u, Db db, IDataProtectionProvider dp) =>
        {
            var cur = HeatSettings.Load(db, dp);
            var tool = ItsmTools.Get(cur.Tool);
            var variant = input.Variant ?? cur.Variant;
            if (variant is not (HeatSettings.Cloud or HeatSettings.Server)) return Http.Fail(400, "Unbekannte Variante. Erlaubt: Cloud, Server.");
            var host = (input.Host ?? cur.Host).Trim().TrimEnd('.').ToLowerInvariant();
            if (HeatSettings.HostProblem(tool.Id, variant, host) is { } problem) return Http.Fail(400, problem);
            var interval = input.IntervalMinutes ?? cur.IntervalMinutes;
            if (interval is < 5 or > 1440) return Http.Fail(400, "Abgleich alle 5 bis 1440 Minuten.");
            var approved = HeatSettings.ParseStatuses(input.ApprovedStatuses ?? string.Join(", ", cur.ApprovedStatuses));
            if (approved.Length == 0) return Http.Fail(400, "Mindestens ein Status muss als genehmigt gelten.");
            var key = input.ApiKey?.Trim() ?? "";
            if (key.Length > 2000 || key.Any(char.IsControl)) return Http.Fail(400, "Der Schlüssel ist ungültig.");
            var user = Clean(input.User ?? cur.User, 200);
            if (user.Any(char.IsControl) || user.Contains(':')) return Http.Fail(400, "Der Benutzer ist ungültig.");
            var auth = (input.Auth ?? cur.Auth) == HeatSettings.AuthBasic ? HeatSettings.AuthBasic : HeatSettings.AuthApiKey;
            var project = Clean(input.Project ?? cur.Project, 20).ToUpperInvariant();
            if (tool.Id == ItsmTools.Jira && project.Length > 0 && !HeatSettings.ValidProject(project)) return Http.Fail(400, "Der Projektschlüssel ist ungültig, z. B. «ITSM».");
            // Der gespeicherte Schlüssel gehört zu Tool und Adresse und geht nie an ein anderes Tool oder eine andere Adresse.
            if (key.Length == 0 && input.RemoveKey != true && cur.ApiKey is not null && host.Length > 0 && host != cur.Host)
                return Http.Fail(400, HeatSettings.KeyAgain);
            if (key.Length == 0 && input.RemoveKey != true && cur.ApiKey is not null && host.Length > 0 && cur.ApiTool != tool.Id)
                return Http.Fail(400, HeatSettings.KeyAgainTool);
            // Auch Benutzer bzw. E-Mail gehören zum Schlüssel: ein anderer Benutzer braucht ein eigenes Passwort oder Token.
            if (key.Length == 0 && input.RemoveKey != true && cur.ApiKey is not null && user != cur.User && (tool.Id == ItsmTools.Jira || auth == HeatSettings.AuthBasic))
                return Http.Fail(400, "Der Benutzer ist neu. Bitte Passwort oder Token noch einmal eingeben.");
            var values = new Dictionary<string, string>
            {
                [HeatSettings.KeyVariant] = variant, [HeatSettings.KeyHost] = host,
                [HeatSettings.KeyInterval] = interval.ToString(CultureInfo.InvariantCulture), [HeatSettings.KeyApproved] = string.Join(", ", approved),
                [HeatSettings.KeyUser] = user, [HeatSettings.KeyAuth] = auth, [HeatSettings.KeyProject] = project,
            };
            if (key.Length > 0)
            {
                values[HeatSettings.KeyApiKey] = dp.CreateProtector(HeatSettings.Purpose).Protect(key);
                values[HeatSettings.KeyApiTool] = tool.Id;
            }
            db.Write(tx =>
            {
                foreach (var (k, v) in values)
                    tx.SetSetting(k, v);
                if (input.RemoveKey == true && key.Length == 0) tx.Exec("DELETE FROM settings WHERE key=$a", HeatSettings.KeyApiKey);
                tx.Audit(u.Login(), "Anbindung Ticket-System eingerichtet",
                    $"{tool.Name}, {variant}, {(host.Length > 0 ? host : "ohne Adresse")}, alle {interval} Minuten, genehmigt: {string.Join(", ", approved)}"
                    + (tool.Id == ItsmTools.Jira && project.Length > 0 ? $", Projekt {project}" : "")
                    + (user.Length > 0 && (tool.Id == ItsmTools.Jira || auth == HeatSettings.AuthBasic) ? $", Konto {user}" : "")
                    + (key.Length > 0 ? ", Schlüssel gesetzt" : input.RemoveKey == true ? ", Schlüssel entfernt" : ""));
                return 0;
            });
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        // Testet mit den Angaben aus dem Assistenten; ohne neuen Schlüssel mit dem gespeicherten. Schreibt nichts ins Ticket-System.
        app.MapPost("/api/heat/test", async (HeatTestIn input, ClaimsPrincipal u, Db db, IDataProtectionProvider dp, ItsmClients clients, CancellationToken ct) =>
        {
            var cur = HeatSettings.Load(db, dp);
            var tool = ItsmTools.Get(cur.Tool);
            if (tool.Api.Length == 0) return Http.Fail(400, $"Für {tool.Name} gibt es keine direkte Anbindung. Bitte den Export importieren.");
            var variant = input.Variant ?? cur.Variant;
            var host = (input.Host ?? cur.Host).Trim().TrimEnd('.').ToLowerInvariant();
            if (host.Length == 0) return Http.Fail(400, "Bitte zuerst die Adresse eingeben.");
            if (HeatSettings.HostProblem(tool.Id, variant, host) is { } problem) return Http.Fail(400, problem);
            var user = Clean(input.User ?? cur.User, 200);
            var auth = (input.Auth ?? cur.Auth) == HeatSettings.AuthBasic ? HeatSettings.AuthBasic : HeatSettings.AuthApiKey;
            var project = Clean(input.Project ?? cur.Project, 20).ToUpperInvariant();
            var reuse = string.IsNullOrWhiteSpace(input.ApiKey);
            if (reuse && cur.ApiKey is not null && host != cur.Host) return Http.Fail(400, HeatSettings.KeyAgain);
            if (reuse && cur.ApiKey is not null && cur.ApiTool != tool.Id) return Http.Fail(400, HeatSettings.KeyAgainTool);
            if (reuse && cur.ApiKey is not null && user != cur.User && (tool.Id == ItsmTools.Jira || auth == HeatSettings.AuthBasic))
                return Http.Fail(400, "Der Benutzer ist neu. Bitte Passwort oder Token noch einmal eingeben.");
            var key = reuse ? cur.ApiKey : input.ApiKey!.Trim();
            if (key is null) return Http.Fail(400, "Bitte zuerst den Schlüssel eingeben.");
            if (key.Length > 2000 || key.Any(char.IsControl)) return Http.Fail(400, "Der Schlüssel ist ungültig.");
            if (user.Any(char.IsControl) || user.Contains(':')) return Http.Fail(400, "Der Benutzer ist ungültig.");
            if (tool.Id == ItsmTools.Jira && !HeatSettings.ValidProject(project)) return Http.Fail(400, "Bitte den Projektschlüssel eingeben, z. B. «ITSM».");
            if ((tool.Id == ItsmTools.Jira && variant == HeatSettings.Cloud || tool.Id == ItsmTools.ServiceNow && auth == HeatSettings.AuthBasic) && user.Length == 0)
                return Http.Fail(400, tool.Id == ItsmTools.Jira ? "Bitte die E-Mail des Lese-Kontos eingeben." : "Bitte den technischen Benutzer eingeben.");
            if (await NetGuard.HeatProblem(host, ct) is { } local) return Http.Fail(400, local);
            var probe = cur with { Variant = variant, Host = host, ApiKey = key, User = user, Auth = auth, Project = project, ApiTool = tool.Id };
            var result = await clients.Test(probe, key, ct)!;
            db.Write(tx => { tx.Audit(u.Login(), "Verbindung Ticket-System getestet", $"{tool.Name}, {host}: {(result.Ok ? "erfolgreich" : result.Checks.First(c => c.State == "bad").Title)}"); return 0; });
            return Results.Ok(result);
        }).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/heat/sync", async (ClaimsPrincipal u, Db db, IDataProtectionProvider dp, ItsmClients clients, CancellationToken ct) =>
        {
            var (ok, message, count) = await HeatScheduler.SyncNow(db, clients, HeatSettings.Load(db, dp), u.Login(), ct);
            return ok ? Results.Ok(new { message, count }) : Http.Fail(502, message);
        }).RequireAuthorization(Roles.Admin);

        // Alle aus Exporten importierten Changes und alle Incidents und Problems löschen. Einträge in Releases bleiben, wie sie sind.
        app.MapDelete("/api/heat/imported", (ClaimsPrincipal u, Db db) =>
        {
            var (changes, incidents, problems) = db.Write(tx =>
            {
                var c = tx.Exec("DELETE FROM heat_changes WHERE source='Export'");
                var i = tx.Exec("DELETE FROM heat_incidents");
                var pr = tx.Exec("DELETE FROM heat_problems");
                tx.Audit(u.Login(), "Ticket-Importe gelöscht", $"{c} Changes aus Exporten, {i} Incidents und {pr} Problems gelöscht, Einträge in Releases unverändert");
                return (c, i, pr);
            });
            return Results.Ok(new { changes, incidents, problems });
        }).RequireAuthorization(Roles.Admin);

        // Ohne commit=true nur Vorschau: erkannte Art (Changes, Incidents oder Problems), Anzahl und Spalten, nichts gespeichert.
        // kind=Changes|Incidents|Problems übersteuert die Erkennung, tool=… liest nach den Regeln eines anderen Tools als des gewählten.
        app.MapPost("/api/heat/import", async (string? name, string? kind, string? tool, bool? commit, ClaimsPrincipal u, Db db, HttpContext ctx) =>
        {
            if (string.IsNullOrWhiteSpace(name)) return Http.Fail(400, "Dateiname fehlt");
            if (kind is not (null or "" or HeatImport.Changes or HeatImport.Incidents or HeatImport.Problems)) return Http.Fail(400, "Unbekannte Art. Erlaubt: Changes, Incidents, Problems.");
            if (!string.IsNullOrEmpty(tool) && !ItsmTools.Exists(tool)) return Http.Fail(400, "Unbekanntes Tool.");
            var choice = ItsmTools.Load(db);
            var profile = string.IsNullOrEmpty(tool) ? choice.Tool : ItsmTools.Get(tool);
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } f) f.MaxRequestBodySize = AdminApi.ImportMaxBytes;
            using var ms = new MemoryStream();
            try { await ctx.Request.Body.CopyToAsync(ms); }
            catch (BadHttpRequestException) { return Http.Fail(400, "Die Datei ist grösser als 20 MB."); }
            if (ms.Length == 0) return Http.Fail(400, "Die Datei ist leer.");
            ms.Position = 0;
            // Prüfwert der Datei im Audit-Trail: belegt später, welche Datei über das Gate entschieden hat.
            var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(ms)).ToLowerInvariant();
            ms.Position = 0;
            var file = Path.GetFileName(name);
            List<HeatChange> changes;
            var info = new HeatReadInfo();
            try { (kind, changes) = HeatImport.ReadAny(TableReader.Read(file, ms), string.IsNullOrEmpty(kind) ? null : kind, info, file, profile, choice.Columns); }
            catch (ImportException e) { return Http.Fail(400, e.Message); }
            if (commit != true)
                return Results.Ok(new { kind, count = changes.Count, preview = true, info, tool = profile.Id, toolName = profile.Name,
                    // Was das Importieren entfernen würde: Tickets aus früheren Dateien, die fehlen und an keinem Eintrag hängen.
                    removes = HeatStore.RemoveMissing(db, HeatImport.Table(kind), changes, dryRun: true).Length,
                    columns = changes.SelectMany(c => c.Extra?.Keys ?? []).Distinct().Take(30),
                    sample = changes.Take(5).Select(c => new { c.Number, c.Status, c.Subject }) });
            var (changed, removed) = HeatImport.Commit(db, kind, changes, file, sha, u.Login(), profile);
            return Results.Ok(new { kind, count = changes.Count, changed, removed });
        }).RequireAuthorization(Roles.Admin);
    }
}

/// <summary>Was der Import in der Datei gefunden hat, für die Vorschau.</summary>
public sealed class HeatReadInfo
{
    public string Sheet { get; set; } = "";
    public int HeaderRow { get; set; }
    public string NumberColumn { get; set; } = "";
    public string StatusColumn { get; set; } = "";
    public string SubjectColumn { get; set; } = "";
    public int Rows { get; set; }
    public int NoNumber { get; set; }
    public int NoStatus { get; set; }
    /// <summary>Woran die Art (Changes, Incidents oder Problems) erkannt wurde.</summary>
    public string KindReason { get; set; } = "";
    public int Duplicates { get; set; }
    /// <summary>Zeilen einer anderen Art in derselben Datei (z. B. Incidents in einem Jira-Export mit Changes), nicht übernommen.</summary>
    public int OtherKind { get; set; }
    /// <summary>Tool, nach dessen Regeln gelesen wurde.</summary>
    public string Tool { get; set; } = "";
}

/// <summary>Liest den Export eines Ticket-Systems: die erste Tabelle mit einer Spalte für die Ticketnummer und einer für
/// den Status. Spaltennamen und Nummernform kommen aus dem Profil des Tools (<see cref="ItsmTool"/>); ohne Angabe gilt
/// Ivanti (Heat), wie bisher.</summary>
public static class HeatImport
{
    private static readonly string[] NumberCols = ["changenumber", "change number", "change-nr", "change nr", "changenr", "nummer", "number", "ticket", "id"];

    private static int Find(string[] header, string[] names)
    {
        var h = header.Select(x => TableReader.OneLine(x).ToLowerInvariant()).ToArray();
        foreach (var n in names) { var i = Array.IndexOf(h, n); if (i >= 0) return i; }
        foreach (var n in names) { var i = Array.FindIndex(h, x => x.Contains(n, StringComparison.Ordinal)); if (i >= 0) return i; }
        return -1;
    }

    /// <summary>Spalte mit genau diesem Namen (ohne Gross/klein), für die eigene Zuordnung bei «Anderes Tool».</summary>
    private static int Exact(string[] header, string name) =>
        name.Length == 0 ? -1 : Array.FindIndex(header, x => string.Equals(TableReader.OneLine(x), name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>So viele Zeilen oben im Blatt werden nach der Kopfzeile abgesucht (z. B. wenn Heat eine Titelzeile voranstellt).</summary>
    public const int HeaderSearchRows = 10;
    public const int MaxExtraColumns = 200, MaxExtraValue = 2000;

    /// <summary>Eine Zelle mit genau einer Ticketnummer: «4711», «CHG 4711», «Change #4711», «4711.0». Nicht: Datum, GUID, Text mit mehreren Zahlen.</summary>
    private static readonly System.Text.RegularExpressions.Regex Long = new(@"\d{3,}");
    private static readonly System.Text.RegularExpressions.Regex DateLike = new(@"\d{1,4}[./-]\d{1,2}[./-]\d{1,4}|\d{1,2}:\d{2}");
    public static bool IsTicket(string v)
    {
        v = v.Trim();
        if (v.Length is 0 or > 40 || DateLike.IsMatch(v)) return false;
        if (v.EndsWith(".0", StringComparison.Ordinal)) v = v.TrimEnd('0').TrimEnd('.');
        var runs = Long.Matches(v);
        return runs.Count == 1 && runs[0].Length <= 10;
    }

    /// <summary>Nummer aus einer Zelle: zuerst nach der Form des Tools (z. B. «CHG0030001», «ITSM-12»), sonst wie bisher
    /// genau eine Zahl ab drei Stellen. Bei «Anderes Tool» mit eigener Zuordnung genügt genau eine Zahl ab einer Stelle.</summary>
    public static string? NumberOf(string cell, ItsmTool? tool = null, bool loose = false)
    {
        cell = (cell ?? "").Trim();
        if (tool?.Normalize(cell) is { } n) return n;
        if (cell.EndsWith(".0", StringComparison.Ordinal)) cell = cell[..^2];
        var runs = System.Text.RegularExpressions.Regex.Matches(cell, loose ? @"\d{1,20}" : @"\d{3,10}").Select(m => m.Value.TrimStart('0')).Where(x => x.Length > 0).Distinct().ToArray();
        if (loose && DateLike.IsMatch(cell)) return null;
        return runs.Length == 1 ? runs[0] : null;
    }

    private static bool Counts(string v, ItsmTool? tool) => tool?.Normalize(v) is not null || IsTicket(v);

    /// <summary>Spalte mit den meisten verschiedenen Ticketnummern, unabhängig vom Namen. Für Exporte, in denen die
    /// Kopfzelle der Nummernspalte anders gelesen wird (z. B. als «0»). Bei Gleichstand gewinnt die Spalte weiter links.</summary>
    private static (int Index, int Score) AnyNumberColumn(string[] header, List<string[]> rows, int exclude, ItsmTool? tool)
    {
        var best = (Index: -1, Score: 0);
        var width = Math.Max(header.Length, rows.Count == 0 ? 0 : rows.Max(r => r.Length));
        for (var i = 0; i < width; i++)
        {
            if (i == exclude) continue;
            var score = rows.Select(r => i < r.Length ? r[i].Trim() : "").Where(v => Counts(v, tool)).Distinct().Count();
            if (score > best.Score) best = (i, score);
        }
        return best;
    }

    /// <summary>Spalte für die Ticketnummer: unter allen Spalten, deren Name passt, die mit den meisten verschiedenen
    /// gültigen Nummern. So gewinnt nicht eine frühere Spalte wie «RecId», in der nur zufällig Ziffern stehen.</summary>
    private static (int Index, int Score) NumberColumn(string[] header, List<string[]> rows, string[] names, int exclude, ItsmTool? tool)
    {
        var h = header.Select(x => TableReader.OneLine(x).ToLowerInvariant()).ToArray();
        var best = (Index: -1, Score: 0);
        for (var p = 0; p < names.Length; p++)
            for (var i = 0; i < h.Length; i++)
            {
                if (i == exclude || !(h[i] == names[p] || h[i].Contains(names[p], StringComparison.Ordinal))) continue;
                var score = rows.Select(r => i < r.Length ? r[i].Trim() : "").Where(v => Counts(v, tool)).Distinct().Count();
                if (score > best.Score) best = (i, score);
            }
        return best;
    }
    public const string Changes = HeatImportKinds.Changes, Incidents = HeatImportKinds.Incidents, Problems = HeatImportKinds.Problems;

    /// <summary>Speichert gelesene Tickets wie der Import in den Einstellungen: neue und geänderte übernehmen, fehlende ohne
    /// Eintrag entfernen, alles mit Dateiname, Prüfwert und Tool im Audit-Trail. Gibt geänderte (bei Incidents und
    /// Problems: neue) und entfernte zurück.</summary>
    public static (int Changed, int Removed) Commit(Db db, string kind, List<HeatChange> changes, string file, string sha, string user, ItsmTool? tool = null)
    {
        tool ??= ItsmTools.Get(ItsmTools.Ivanti);
        var from = $" aus {tool.Name}";
        if (kind is Incidents or Problems)
        {
            var isPrb = kind == Problems;
            var added = isPrb ? HeatStore.SaveProblems(db, changes, tool.Id) : HeatStore.SaveIncidents(db, changes, tool.Id);
            var goneI = HeatStore.RemoveMissing(db, Table(kind), changes);
            db.Write(tx => { tx.Audit(user, isPrb ? "Problems importiert" : "Incidents importiert", $"{file}{from} (SHA-256 {sha}): {changes.Count} {kind}, {added} neu"
                + (goneI.Length > 0 ? $", {goneI.Length} nicht mehr in der Datei und ohne Eintrag entfernt ({string.Join(", ", goneI.Take(20))})" : "")); return 0; });
            return (added, goneI.Length);
        }
        var changed = HeatStore.Save(db, changes, "Export", user, $"{changes.Count} Changes aus {file}", tool.Id);
        var gone = HeatStore.RemoveMissing(db, false, changes);
        db.Write(tx => { tx.Audit(user, "Ticket-Export importiert", $"{file}{from} (SHA-256 {sha}): {changes.Count} Changes, {changed} mit neuem Status"
            + (gone.Length > 0 ? $", {gone.Length} nicht mehr in der Datei und ohne Eintrag entfernt ({string.Join(", ", gone.Take(20))})" : "")); return 0; });
        return (changed, gone.Length);
    }

    /// <summary>Tabellenart der Tickets: «changes», «incidents» oder «problems».</summary>
    public static string Table(string? kind) => kind == Incidents ? "incidents" : kind == Problems ? "problems" : "changes";

    public static List<HeatChange> Read(List<SourceTable> tables) => ReadAny(tables).List;

    /// <summary>Hinweis auf die Art aus einem Namen (Datei oder Blatt): «Incident Export …» → Incidents. Nennt der Name
    /// beides oder keines, kein Hinweis.</summary>
    private static string? KindFromName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var found = new List<string>();
        if (name.Contains("incident", StringComparison.OrdinalIgnoreCase)) found.Add(Incidents);
        if (name.Contains("change", StringComparison.OrdinalIgnoreCase)) found.Add(Changes);
        if (name.Contains("problem", StringComparison.OrdinalIgnoreCase)) found.Add(Problems);
        return found.Count == 1 ? found[0] : null;
    }

    // Spalten, die es nur in der einen Art gibt (Ivanti-Exporte und übliche Varianten).
    private static readonly string[] IncidentHints = ["incident", "urgency", "impact", "resolution", "resolved", "affected", "dringlichkeit", "störung"];
    private static readonly string[] ProblemHints = ["problem", "root cause", "ursache", "workaround", "known error", "bekannter fehler"];
    private static readonly string[] ChangeHints = ["change", "cab", "risk level", "implementation", "approval", "voted", "fulfillment", "backout", "rollback"];

    /// <summary>Hinweis aus den Spaltenköpfen: welche Art mehr typische Spalten hat.</summary>
    private static string? KindFromHeader(string[] header)
    {
        int Count(string[] hints) => header.Count(x => hints.Any(k => x.Contains(k, StringComparison.OrdinalIgnoreCase)));
        int inc = Count(IncidentHints), chg = Count(ChangeHints), prb = Count(ProblemHints);
        var max = Math.Max(inc, Math.Max(chg, prb));
        if (max == 0 || (inc == max ? 1 : 0) + (chg == max ? 1 : 0) + (prb == max ? 1 : 0) > 1) return null;
        return prb == max ? Problems : inc == max ? Incidents : Changes;
    }

    /// <summary>Art aus der Form der Nummern (z. B. ServiceNow «INC…»): die Art, zu der mindestens drei Viertel der Nummern passen.</summary>
    private static string? KindFromNumbers(ItsmTool? tool, List<string[]> rows, int col)
    {
        if (tool is null || col < 0) return null;
        var kinds = rows.Select(r => col < r.Length ? tool.KindOf(r[col]) : null).Where(k => k is not null).ToList();
        var top = kinds.GroupBy(k => k).OrderByDescending(g => g.Count()).FirstOrDefault();
        return top is not null && top.Count() * 4 >= Math.Max(1, rows.Count(r => col < r.Length && r[col].Trim().Length > 0)) * 3 ? top.Key : null;
    }

    /// <summary>Art aus einer Typ-Spalte (z. B. Jira «Vorgangstyp»): die häufigste erkennbare Art.</summary>
    private static string? KindFromTypeColumn(List<string[]> rows, int col)
    {
        if (col < 0) return null;
        var top = rows.Select(r => col < r.Length ? ItsmTools.KindFromTypeValue(r[col]) : null).Where(k => k is not null)
            .GroupBy(k => k).OrderByDescending(g => g.Count()).FirstOrDefault();
        return top?.Key;
    }

    /// <summary>Liest Changes, Incidents oder Problems. <paramref name="tool"/> bestimmt Spaltennamen und Nummernform
    /// (ohne Angabe: Ivanti), <paramref name="custom"/> ist die eigene Zuordnung bei «Anderes Tool».</summary>
    public static (string Kind, List<HeatChange> List) ReadAny(List<SourceTable> tables, string? force = null, HeatReadInfo? info = null, string? fileName = null,
        ItsmTool? tool = null, ItsmColumns? custom = null)
    {
        tool ??= ItsmTools.Get(ItsmTools.Ivanti);
        if (tool.Id == ItsmTools.Other) return ReadCustom(tables, force, info, fileName, custom ?? ItsmColumns.Empty);
        var keyed = tool.ChangeKey is not null || tool.AnyKey is not null ? tool : null;
        string? diag = null;
        foreach (var t in tables)
        {
            // Kopfzeile: die erste Zeile, in der Spalten für Nummer und Status stehen.
            for (var skip = -1; skip < Math.Min(HeaderSearchRows, t.Rows.Count); skip++)
            {
                var header = skip < 0 ? t.Header : t.Rows[skip];
                var st = Find(header, tool.StatusCols);
                if (st < 0) continue;
                var data = t.Rows.Skip(skip + 1).ToList();
                var typeCol = tool.KindCols.Length > 0 ? Find(header, tool.KindCols) : -1;
                if (typeCol == st) typeCol = -1;
                (int Index, int Score) change = force is Incidents or Problems ? (-1, 0) : NumberColumn(header, data, tool.ChangeCols, st, keyed);
                (int Index, int Score) incident = force is Changes or Problems ? (-1, 0) : NumberColumn(header, data, tool.IncidentCols, st, keyed);
                (int Index, int Score) problem = force is Changes or Incidents ? (-1, 0) : NumberColumn(header, data, tool.ProblemCols, st, keyed);
                // Teilen sich alle Arten dieselbe Spalte (z. B. ServiceNow «Number»), verrät die Form der Nummern die Art.
                var shared = new[] { change, incident, problem }.Where(x => x.Index >= 0).OrderByDescending(x => x.Score).DefaultIfEmpty((Index: -1, Score: 0)).First();
                // Art: 1. gewählt, 2. Form der Nummern («INC…»), 3. Typ-Spalte, 4. Datei- oder Blattname («Incident Export …»),
                // 5. klar mehr verschiedene Nummern in der Spalte der einen Art (die eigene Nummer ist pro Zeile verschieden,
                // ein verknüpfter Change hat weniger), 6. typische Spalten, 7. Changes.
                string kind, reason;
                if (force is not null) (kind, reason) = (force, "gewählt");
                else if (KindFromNumbers(keyed, data, shared.Index) is { } byForm) (kind, reason) = (byForm, "an der Form der Nummern erkannt");
                else if (KindFromTypeColumn(data, typeCol) is { } byType) (kind, reason) = (byType, "an der Spalte «" + TableReader.OneLine(header[typeCol]) + "» erkannt");
                else if (KindFromName(fileName) is { } byFile) (kind, reason) = (byFile, "am Dateinamen erkannt");
                else if (KindFromName(t.Name) is { } bySheet) (kind, reason) = (bySheet, "am Blattnamen erkannt");
                else if (incident.Index != change.Index && incident.Score > 2 * Math.Max(change.Score, problem.Score)) (kind, reason) = (Incidents, "an der Spalte «" + TableReader.OneLine(header[incident.Index]) + "» erkannt");
                else if (change.Index != incident.Index && change.Score > 2 * Math.Max(incident.Score, problem.Score)) (kind, reason) = (Changes, "an der Spalte «" + TableReader.OneLine(header[change.Index]) + "» erkannt");
                else if (problem.Index != change.Index && problem.Score > 2 * Math.Max(change.Score, incident.Score)) (kind, reason) = (Problems, "an der Spalte «" + TableReader.OneLine(header[problem.Index]) + "» erkannt");
                else if (KindFromHeader(header) is { } byHeader) (kind, reason) = (byHeader, "an typischen Spalten erkannt");
                else
                {
                    var top = Math.Max(change.Score, Math.Max(incident.Score, problem.Score));
                    (kind, reason) = (change.Score == top ? Changes : incident.Score == top ? Incidents : Problems, "keine klaren Hinweise, bitte prüfen");
                }
                var (num, named) = kind == Changes ? change : kind == Incidents ? incident : problem;
                if (num < 0) (num, named) = NumberColumn(header, data, NumberCols, st, keyed);
                // Passt der Name nicht oder hat die gefundene Spalte kaum Nummern, entscheidet der Inhalt: die Spalte, in der
                // in mindestens einem Viertel der Zeilen eine eigene Nummer steht und die doppelt so viele hat wie die per Name gefundene.
                var any = AnyNumberColumn(header, data, st, keyed);
                var byContent = any.Index >= 0 && any.Index != num && any.Index != typeCol && any.Score >= Math.Max(3, data.Count / 4) && any.Score > 2 * named;
                if (byContent) num = any.Index;
                if (num < 0)
                {
                    // Für die Fehlermeldung: was in den Spalten steht, die nach Ticketnummer aussehen.
                    diag ??= string.Join("; ", header.Select((x, i) => (Name: TableReader.OneLine(x), i))
                        .Where(x => tool.ChangeCols.Concat(tool.IncidentCols).Concat(tool.ProblemCols).Any(n => x.Name.Contains(n, StringComparison.OrdinalIgnoreCase)))
                        .Take(4).Select(x => $"«{x.Name}»: " + string.Join(", ", data.Take(3).Select(r => x.i < r.Length ? "«" + (r[x.i].Length > 30 ? r[x.i][..30] : r[x.i]) + "»" : "«»"))));
                    continue;
                }
                // Enthält die Datei mehrere Arten (Typ-Spalte oder Form der Nummern), nur die Zeilen der gewählten Art.
                var skipped = 0;
                if (typeCol >= 0 || keyed?.ChangeKey is not null)
                {
                    var before = data.Count;
                    data = data.Where(r =>
                    {
                        var k = (typeCol >= 0 && typeCol < r.Length ? ItsmTools.KindFromTypeValue(r[typeCol]) : null)
                            ?? (num < r.Length ? keyed?.KindOf(r[num]) : null);
                        return k is null || k == kind;
                    }).ToList();
                    skipped = before - data.Count;
                }
                if (info is not null)
                {
                    info.Sheet = t.Name; info.HeaderRow = skip < 0 ? 1 : skip + 2;
                    var nn = num < header.Length ? TableReader.OneLine(header[num]) : "";
                    info.NumberColumn = byContent ? $"{(nn.Length > 0 ? nn : "ohne Namen")}, Spalte {num + 1}, nach Inhalt erkannt" : nn;
                    info.StatusColumn = TableReader.OneLine(header[st]);
                    info.KindReason = reason;
                    info.OtherKind = skipped;
                    info.Tool = tool.Name;
                }
                return (kind, ReadRows(header, data, num, st, Find(header, tool.SubjectCols), info, tool, false));
            }
        }
        var first = tables.FirstOrDefault();
        var seen = first is null ? "" : " Gefundene Spalten im ersten Blatt: " + string.Join(", ", first.Header.Take(12).Select(TableReader.OneLine)) + (first.Header.Length > 12 ? " …" : "") + ".";
        var example = tool.Id == ItsmTools.Ivanti ? "«Change» oder «ChangeNumber»" : "«" + (tool.ChangeCols.FirstOrDefault() ?? "Number") + "»";
        throw new ImportException($"Keine Spalten für Ticketnummer und Status gefunden ({tool.Name}). Erwartet werden Überschriften wie {example} und «{tool.StatusCols[0]}», darunter Zeilen mit einer Nummer pro Zelle."
            + (string.IsNullOrEmpty(diag) ? seen : " Gelesene Werte: " + diag + ".")
            + " Passt das Tool nicht, unter Einstellungen › Ticket-System ein anderes wählen oder «Anderes Tool» mit eigener Zuordnung.");
    }

    /// <summary>«Anderes Tool»: Spalten genau nach der gespeicherten Zuordnung.</summary>
    private static (string Kind, List<HeatChange> List) ReadCustom(List<SourceTable> tables, string? force, HeatReadInfo? info, string? fileName, ItsmColumns c)
    {
        if (c.Number.Length == 0 || c.Status.Length == 0)
            throw new ImportException("Für «Anderes Tool» zuerst unter Einstellungen › Ticket-System › «Spalten zuordnen» festlegen, welche Spalte die Nummer und welche den Status enthält.");
        foreach (var t in tables)
            for (var skip = -1; skip < Math.Min(HeaderSearchRows, t.Rows.Count); skip++)
            {
                var header = skip < 0 ? t.Header : t.Rows[skip];
                int num = Exact(header, c.Number), st = Exact(header, c.Status);
                if (num < 0 || st < 0) continue;
                var data = t.Rows.Skip(skip + 1).ToList();
                var typeCol = Exact(header, c.Kind);
                string kind, reason;
                if (force is not null) (kind, reason) = (force, "gewählt");
                else if (KindFromTypeColumn(data, typeCol) is { } byType) (kind, reason) = (byType, "an der Spalte «" + c.Kind + "» erkannt");
                else if (KindFromName(fileName) is { } byFile) (kind, reason) = (byFile, "am Dateinamen erkannt");
                else if (KindFromName(t.Name) is { } bySheet) (kind, reason) = (bySheet, "am Blattnamen erkannt");
                else (kind, reason) = (Changes, "keine Hinweise, als Changes angenommen, bitte prüfen");
                var skipped = 0;
                if (typeCol >= 0)
                {
                    var before = data.Count;
                    data = data.Where(r => (typeCol < r.Length ? ItsmTools.KindFromTypeValue(r[typeCol]) : null) is not { } k || k == kind).ToList();
                    skipped = before - data.Count;
                }
                if (info is not null)
                {
                    info.Sheet = t.Name; info.HeaderRow = skip < 0 ? 1 : skip + 2;
                    info.NumberColumn = TableReader.OneLine(header[num]); info.StatusColumn = TableReader.OneLine(header[st]);
                    info.KindReason = reason; info.OtherKind = skipped; info.Tool = ItsmTools.Get(ItsmTools.Other).Name;
                }
                return (kind, ReadRows(header, data, num, st, Exact(header, c.Subject), info, null, true));
            }
        var first = tables.FirstOrDefault();
        throw new ImportException($"Die zugeordneten Spalten «{c.Number}» und «{c.Status}» stehen nicht in der Datei."
            + (first is null ? "" : " Gefundene Spalten: " + string.Join(", ", first.Header.Take(15).Select(TableReader.OneLine)) + (first.Header.Length > 15 ? " …" : "") + "."));
    }

    private static List<HeatChange> ReadRows(string[] header, IEnumerable<string[]> rows, int num, int st, int subj, HeatReadInfo? info, ItsmTool? tool, bool loose)
    {
        if (info is not null) info.SubjectColumn = subj >= 0 && subj < header.Length ? TableReader.OneLine(header[subj]) : "";
        var names = header.Select((x, i) => TableReader.OneLine(x) is { Length: > 0 } n ? n : $"Spalte {i + 1}").ToArray();
        string Col(int i) => i >= 0 && i < names.Length ? names[i] : $"Spalte {i + 1}";
        // Alle übrigen Spalten kommen als «Weitere Angaben» mit, gleichnamige nur einmal. Die Nummernspalte auch dann,
        // wenn das Tool sie umformt (z. B. «CHG0030001» → 30001): so bleibt die Originalnummer sichtbar.
        var keepNumber = tool is not null && (tool.ChangeKey is not null || tool.AnyKey is not null);
        var extraCols = Enumerable.Range(0, names.Length).Where(i => (i != num || keepNumber) && i != st && i != subj)
            .GroupBy(i => names[i], StringComparer.OrdinalIgnoreCase).Select(g => g.First()).Take(MaxExtraColumns).ToArray();
        var list = new Dictionary<string, HeatChange>();
        // Jira: «ITSM-12» und «OPS-12» ergäben beide die Nummer 12. Ein Export darf deshalb nur ein Projekt enthalten.
        var projects = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            string C(int i) => i >= 0 && i < row.Length ? row[i].Trim() : "";
            var number = NumberOf(C(num), tool, loose);
            if (info is not null) info.Rows++;
            if (number is null) { if (info is not null) info.NoNumber++; continue; }
            if (tool?.Id == ItsmTools.Jira && tool.AnyKey!.IsMatch(C(num)) && C(num).LastIndexOf('-') is > 0 and var dash) projects.Add(C(num)[..dash]);
            if (projects.Count > 1)
                throw new ImportException($"Die Datei enthält Vorgänge aus mehreren Jira-Projekten ({string.Join(", ", projects)}). " +
                    "Gleiche Nummern würden sonst vermischt. Bitte in Jira nach einem Projekt filtern und neu exportieren.");
            if (C(st).Length == 0) { if (info is not null) info.NoStatus++; continue; }
            if (info is not null && list.ContainsKey(number)) info.Duplicates++;
            var extra = new Dictionary<string, string>();
            foreach (var i in extraCols)
                if (C(i) is { Length: > 0 } v) extra[names[i]] = v.Length > MaxExtraValue ? v[..MaxExtraValue] : v;
            var subject = C(subj);
            // Heat schreibt einen Change mehrfach, wenn er z. B. mehrere Abstimmungen («Voted On/By») hat.
            // Diese Zeilen werden zusammengeführt: verschiedene Werte einer Spalte stehen untereinander.
            if (list.TryGetValue(number, out var prev))
            {
                foreach (var (k, v) in prev.Extra!)
                    if (!extra.TryGetValue(k, out var nv)) extra[k] = v;
                    else if (nv != v && !v.Split('\n').Contains(nv)) { var j = v + "\n" + nv; extra[k] = j.Length > MaxExtraValue ? j[..MaxExtraValue] : j; }
                    else extra[k] = v;
                if (subject.Length == 0) subject = prev.Subject;
            }
            list[number] = new HeatChange(number, C(st).Length > 100 ? C(st)[..100] : C(st), subject, extra);
        }
        if (list.Count == 0) throw new ImportException($"Die Datei enthält keine Zeile mit Ticketnummer und Status (Nummer gesucht in «{Col(num)}», Status in «{Col(st)}»).");
        return list.Values.ToList();
    }
}
