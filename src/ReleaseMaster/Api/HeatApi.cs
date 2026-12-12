using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record HeatIn(string? Variant, string? Host, string? ApiKey, bool? RemoveKey, int? IntervalMinutes, string? ApprovedStatuses);
public sealed record HeatTestIn(string? Variant, string? Host, string? ApiKey);

/// <summary>Heat-Anbindung: Einrichten, Verbindungstest, Abgleich und Import eines Exports. Nur Administratoren.</summary>
public static class HeatApi
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/heat", (Db db, IDataProtectionProvider dp) =>
        {
            var s = HeatSettings.Load(db, dp);
            var runs = db.Query("SELECT ts, source, ok, count, message FROM heat_runs ORDER BY id DESC LIMIT 10",
                r => new { ts = r.GetString(0), source = r.GetString(1), ok = r.GetInt64(2) == 1, count = r.GetInt64(3), message = r.GetString(4) });
            var state = HeatState.Load(db);
            return new
            {
                variant = s.Variant, host = s.Host, hasKey = s.ApiKey is not null, keyUnreadable = s.KeyUnreadable,
                intervalMinutes = s.IntervalMinutes, approvedStatuses = string.Join(", ", s.ApprovedStatuses),
                active = state.Active, changes = state.Status.Count, dataAt = state.DataAt?.ToString("o"), source = state.Source, runs,
                exportChanges = Convert.ToInt64(db.Query("SELECT COUNT(*) FROM heat_changes WHERE source='Export'", r => r.GetInt64(0)).Single()),
                incidents = Convert.ToInt64(db.Query("SELECT COUNT(*) FROM heat_incidents", r => r.GetInt64(0)).Single()),
                problems = Convert.ToInt64(db.Query("SELECT COUNT(*) FROM heat_problems", r => r.GetInt64(0)).Single()),
            };
        }).RequireAuthorization(Roles.Admin);

        app.MapPut("/api/heat", (HeatIn input, ClaimsPrincipal u, Db db, IDataProtectionProvider dp) =>
        {
            var cur = HeatSettings.Load(db, dp);
            var variant = input.Variant ?? cur.Variant;
            if (variant is not (HeatSettings.Cloud or HeatSettings.Server)) return Http.Fail(400, "Unbekannte Variante. Erlaubt: Cloud, Server.");
            var host = (input.Host ?? cur.Host).Trim().TrimEnd('.').ToLowerInvariant();
            if (HeatSettings.HostProblem(variant, host) is { } problem) return Http.Fail(400, problem);
            var interval = input.IntervalMinutes ?? cur.IntervalMinutes;
            if (interval is < 5 or > 1440) return Http.Fail(400, "Abgleich alle 5 bis 1440 Minuten.");
            var approved = HeatSettings.ParseStatuses(input.ApprovedStatuses ?? string.Join(", ", cur.ApprovedStatuses));
            if (approved.Length == 0) return Http.Fail(400, "Mindestens ein Status muss als genehmigt gelten.");
            var key = input.ApiKey?.Trim() ?? "";
            if (key.Length > 500 || key.Any(char.IsControl)) return Http.Fail(400, "Der Schlüssel ist ungültig.");
            // Der gespeicherte Schlüssel gehört zur gespeicherten Adresse und geht nie an eine andere.
            if (key.Length == 0 && input.RemoveKey != true && cur.ApiKey is not null && host.Length > 0 && host != cur.Host)
                return Http.Fail(400, HeatSettings.KeyAgain);
            var values = new Dictionary<string, string>
            {
                [HeatSettings.KeyVariant] = variant, [HeatSettings.KeyHost] = host,
                [HeatSettings.KeyInterval] = interval.ToString(CultureInfo.InvariantCulture), [HeatSettings.KeyApproved] = string.Join(", ", approved),
            };
            if (key.Length > 0) values[HeatSettings.KeyApiKey] = dp.CreateProtector(HeatSettings.Purpose).Protect(key);
            db.Write(tx =>
            {
                foreach (var (k, v) in values)
                    tx.SetSetting(k, v);
                if (input.RemoveKey == true && key.Length == 0) tx.Exec("DELETE FROM settings WHERE key=$a", HeatSettings.KeyApiKey);
                tx.Audit(u.Login(), "Heat-Anbindung eingerichtet",
                    $"{variant}, {(host.Length > 0 ? host : "ohne Adresse")}, alle {interval} Minuten, genehmigt: {string.Join(", ", approved)}"
                    + (key.Length > 0 ? ", Schlüssel gesetzt" : input.RemoveKey == true ? ", Schlüssel entfernt" : ""));
                return 0;
            });
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        // Testet mit den Angaben aus dem Assistenten; ohne neuen Schlüssel mit dem gespeicherten. Schreibt nichts nach Heat.
        app.MapPost("/api/heat/test", async (HeatTestIn input, ClaimsPrincipal u, Db db, IDataProtectionProvider dp, HeatClient client, CancellationToken ct) =>
        {
            var cur = HeatSettings.Load(db, dp);
            var variant = input.Variant ?? cur.Variant;
            var host = (input.Host ?? cur.Host).Trim().TrimEnd('.').ToLowerInvariant();
            if (host.Length == 0) return Http.Fail(400, "Bitte zuerst die Adresse eingeben.");
            if (HeatSettings.HostProblem(variant, host) is { } problem) return Http.Fail(400, problem);
            if (string.IsNullOrWhiteSpace(input.ApiKey) && cur.ApiKey is not null && host != cur.Host) return Http.Fail(400, HeatSettings.KeyAgain);
            var key = string.IsNullOrWhiteSpace(input.ApiKey) ? cur.ApiKey : input.ApiKey.Trim();
            if (key is null) return Http.Fail(400, "Bitte zuerst den API-Schlüssel eingeben.");
            if (key.Length > 500 || key.Any(char.IsControl)) return Http.Fail(400, "Der Schlüssel ist ungültig.");
            if (await NetGuard.HeatProblem(host, ct) is { } local) return Http.Fail(400, local);
            var result = await client.Test(host, key, ct);
            db.Write(tx => { tx.Audit(u.Login(), "Heat-Verbindung getestet", $"{host}: {(result.Ok ? "erfolgreich" : result.Checks.First(c => c.State == "bad").Title)}"); return 0; });
            return Results.Ok(result);
        }).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/heat/sync", async (ClaimsPrincipal u, Db db, IDataProtectionProvider dp, HeatClient client, CancellationToken ct) =>
        {
            var (ok, message, count) = await HeatScheduler.SyncNow(db, client, HeatSettings.Load(db, dp), u.Login(), ct);
            return ok ? Results.Ok(new { message, count }) : Http.Fail(502, message);
        }).RequireAuthorization(Roles.Admin);

        // Notlösung ohne Zugang: CSV oder Excel aus Heat mit Ticketnummer und Status.
        // Alle aus Exporten importierten Changes und alle Incidents löschen. Einträge in Releases bleiben, wie sie sind.
        app.MapDelete("/api/heat/imported", (ClaimsPrincipal u, Db db) =>
        {
            var (changes, incidents, problems) = db.Write(tx =>
            {
                var c = tx.Exec("DELETE FROM heat_changes WHERE source='Export'");
                var i = tx.Exec("DELETE FROM heat_incidents");
                var pr = tx.Exec("DELETE FROM heat_problems");
                tx.Audit(u.Login(), "Heat-Importe gelöscht", $"{c} Changes aus Exporten, {i} Incidents und {pr} Problems gelöscht, Einträge in Releases unverändert");
                return (c, i, pr);
            });
            return Results.Ok(new { changes, incidents, problems });
        }).RequireAuthorization(Roles.Admin);

        // Ohne commit=true nur Vorschau: erkannte Art (Changes oder Incidents), Anzahl und Spalten, nichts gespeichert.
        // kind=Changes|Incidents übersteuert die Erkennung.
        app.MapPost("/api/heat/import", async (string? name, string? kind, bool? commit, ClaimsPrincipal u, Db db, HttpContext ctx) =>
        {
            if (string.IsNullOrWhiteSpace(name)) return Http.Fail(400, "Dateiname fehlt");
            if (kind is not (null or "" or HeatImport.Changes or HeatImport.Incidents or HeatImport.Problems)) return Http.Fail(400, "Unbekannte Art. Erlaubt: Changes, Incidents, Problems.");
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
            try { (kind, changes) = HeatImport.ReadAny(TableReader.Read(file, ms), string.IsNullOrEmpty(kind) ? null : kind, info, file); }
            catch (ImportException e) { return Http.Fail(400, e.Message); }
            if (commit != true)
                return Results.Ok(new { kind, count = changes.Count, preview = true, info,
                    // Was das Importieren entfernen würde: Tickets aus früheren Dateien, die fehlen und an keinem Eintrag hängen.
                    removes = HeatStore.RemoveMissing(db, HeatImport.Table(kind), changes, dryRun: true).Length,
                    columns = changes.SelectMany(c => c.Extra?.Keys ?? []).Distinct().Take(30),
                    sample = changes.Take(5).Select(c => new { c.Number, c.Status, c.Subject }) });
            var (changed, removed) = HeatImport.Commit(db, kind, changes, file, sha, u.Login());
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
}

/// <summary>Liest einen Heat-Export: die erste Tabelle mit einer Spalte für die Change-Nummer und einer für den Status.</summary>
public static class HeatImport
{
    private static readonly string[] NumberCols = ["changenumber", "change number", "change-nr", "change nr", "changenr", "nummer", "number", "ticket", "id"];
    private static readonly string[] StatusCols = ["status", "state", "zustand"];

    private static int Find(string[] header, string[] names)
    {
        var h = header.Select(x => x.Trim().ToLowerInvariant()).ToArray();
        foreach (var n in names) { var i = Array.IndexOf(h, n); if (i >= 0) return i; }
        foreach (var n in names) { var i = Array.FindIndex(h, x => x.Contains(n, StringComparison.Ordinal)); if (i >= 0) return i; }
        return -1;
    }

    /// <summary>So viele Zeilen oben im Blatt werden nach der Kopfzeile abgesucht (z. B. wenn Heat eine Titelzeile voranstellt).</summary>
    public const int HeaderSearchRows = 10;
    public const int MaxExtraColumns = 200, MaxExtraValue = 2000;

    private static readonly string[] ChangeCols = ["changenumber", "change number", "change-nr", "change nr", "changenr", "change id", "changeid", "change #", "change no", "change"];
    private static readonly string[] IncidentCols = ["incidentnumber", "incident number", "incident-nr", "incident nr", "incidentnr", "incident id", "incidentid", "incident #", "incident no", "incident"];
    private static readonly string[] ProblemCols = ["problemnumber", "problem number", "problem-nr", "problem nr", "problemnr", "problem id", "problemid", "problem #", "problem no", "problem", "prb"];
    private static readonly string[] SubjectCols = ["subject", "betreff", "summary", "zusammenfassung", "kurzbeschreibung", "short description", "titel", "title"];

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

    /// <summary>Spalte mit den meisten verschiedenen Ticketnummern, unabhängig vom Namen. Für Exporte, in denen die
    /// Kopfzelle der Nummernspalte anders gelesen wird (z. B. als «0»). Bei Gleichstand gewinnt die Spalte weiter links.</summary>
    private static (int Index, int Score) AnyNumberColumn(string[] header, List<string[]> rows, int exclude)
    {
        var best = (Index: -1, Score: 0);
        var width = Math.Max(header.Length, rows.Count == 0 ? 0 : rows.Max(r => r.Length));
        for (var i = 0; i < width; i++)
        {
            if (i == exclude) continue;
            var score = rows.Select(r => i < r.Length ? r[i].Trim() : "").Where(IsTicket).Distinct().Count();
            if (score > best.Score) best = (i, score);
        }
        return best;
    }

    /// <summary>Spalte für die Ticketnummer: unter allen Spalten, deren Name passt, die mit den meisten verschiedenen
    /// gültigen Nummern. So gewinnt nicht eine frühere Spalte wie «RecId», in der nur zufällig Ziffern stehen.</summary>
    private static (int Index, int Score) NumberColumn(string[] header, List<string[]> rows, string[] names, int exclude)
    {
        var h = header.Select(x => TableReader.OneLine(x).ToLowerInvariant()).ToArray();
        var best = (Index: -1, Score: 0);
        for (var p = 0; p < names.Length; p++)
            for (var i = 0; i < h.Length; i++)
            {
                if (i == exclude || !(h[i] == names[p] || h[i].Contains(names[p], StringComparison.Ordinal))) continue;
                var score = rows.Select(r => i < r.Length ? r[i].Trim() : "").Where(IsTicket).Distinct().Count();
                if (score > best.Score) best = (i, score);
            }
        return best;
    }
    public const string Changes = "Changes", Incidents = "Incidents", Problems = "Problems";

    /// <summary>Speichert gelesene Tickets wie der Import in den Einstellungen: neue und geänderte übernehmen, fehlende ohne
    /// Eintrag entfernen, alles mit Dateiname und Prüfwert im Audit-Trail. Gibt geänderte (bei Incidents und Problems: neue)
    /// und entfernte zurück.</summary>
    public static (int Changed, int Removed) Commit(Db db, string kind, List<HeatChange> changes, string file, string sha, string user)
    {
        if (kind is Incidents or Problems)
        {
            var isPrb = kind == Problems;
            var added = isPrb ? HeatStore.SaveProblems(db, changes) : HeatStore.SaveIncidents(db, changes);
            var goneI = HeatStore.RemoveMissing(db, Table(kind), changes);
            db.Write(tx => { tx.Audit(user, isPrb ? "Heat-Problems importiert" : "Heat-Incidents importiert", $"{file} (SHA-256 {sha}): {changes.Count} {kind}, {added} neu"
                + (goneI.Length > 0 ? $", {goneI.Length} nicht mehr in der Datei und ohne Eintrag entfernt ({string.Join(", ", goneI.Take(20))})" : "")); return 0; });
            return (added, goneI.Length);
        }
        var changed = HeatStore.Save(db, changes, "Export", user, $"{changes.Count} Changes aus {file}");
        var gone = HeatStore.RemoveMissing(db, false, changes);
        db.Write(tx => { tx.Audit(user, "Heat-Export importiert", $"{file} (SHA-256 {sha}): {changes.Count} Changes, {changed} mit neuem Status"
            + (gone.Length > 0 ? $", {gone.Length} nicht mehr in der Datei und ohne Eintrag entfernt ({string.Join(", ", gone.Take(20))})" : "")); return 0; });
        return (changed, gone.Length);
    }

    /// <summary>Tabellenart der Heat-Tickets: «changes», «incidents» oder «problems».</summary>
    public static string Table(string? kind) => kind == Incidents ? "incidents" : kind == Problems ? "problems" : "changes";

    public static List<HeatChange> Read(List<SourceTable> tables) => ReadAny(tables).List;

    /// <summary>Liest Changes oder Incidents. Incidents erkennt der Import an einer Spalte wie «IncidentNumber»
    /// (wenn keine Spalte für die Change-Nummer da ist).</summary>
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

    public static (string Kind, List<HeatChange> List) ReadAny(List<SourceTable> tables, string? force = null, HeatReadInfo? info = null, string? fileName = null)
    {
        string? diag = null;
        foreach (var t in tables)
        {
            // Kopfzeile: die erste Zeile, in der Spalten für Nummer und Status stehen.
            for (var skip = -1; skip < Math.Min(HeaderSearchRows, t.Rows.Count); skip++)
            {
                var header = skip < 0 ? t.Header : t.Rows[skip];
                var st = Find(header, StatusCols);
                if (st < 0) continue;
                var data = t.Rows.Skip(skip + 1).ToList();
                (int Index, int Score) change = force is Incidents or Problems ? (-1, 0) : NumberColumn(header, data, ChangeCols, st);
                (int Index, int Score) incident = force is Changes or Problems ? (-1, 0) : NumberColumn(header, data, IncidentCols, st);
                (int Index, int Score) problem = force is Changes or Incidents ? (-1, 0) : NumberColumn(header, data, ProblemCols, st);
                // Art: 1. gewählt, 2. Datei- oder Blattname («Incident Export …»), 3. klar mehr verschiedene Nummern in der
                // Spalte der einen Art (die eigene Nummer ist pro Zeile verschieden, ein verknüpfter Change hat weniger),
                // 4. typische Spalten, 5. Changes.
                string kind, reason;
                if (force is not null) (kind, reason) = (force, "gewählt");
                else if (KindFromName(fileName) is { } byFile) (kind, reason) = (byFile, "am Dateinamen erkannt");
                else if (KindFromName(t.Name) is { } bySheet) (kind, reason) = (bySheet, "am Blattnamen erkannt");
                else if (incident.Score > 2 * Math.Max(change.Score, problem.Score)) (kind, reason) = (Incidents, "an der Spalte «" + TableReader.OneLine(header[incident.Index]) + "» erkannt");
                else if (change.Score > 2 * Math.Max(incident.Score, problem.Score)) (kind, reason) = (Changes, "an der Spalte «" + TableReader.OneLine(header[change.Index]) + "» erkannt");
                else if (problem.Score > 2 * Math.Max(change.Score, incident.Score)) (kind, reason) = (Problems, "an der Spalte «" + TableReader.OneLine(header[problem.Index]) + "» erkannt");
                else if (KindFromHeader(header) is { } byHeader) (kind, reason) = (byHeader, "an typischen Spalten erkannt");
                else
                {
                    var top = Math.Max(change.Score, Math.Max(incident.Score, problem.Score));
                    (kind, reason) = (change.Score == top ? Changes : incident.Score == top ? Incidents : Problems, "keine klaren Hinweise, bitte prüfen");
                }
                var (num, named) = kind == Changes ? change : kind == Incidents ? incident : problem;
                if (num < 0) (num, named) = NumberColumn(header, data, NumberCols, st);
                // Passt der Name nicht oder hat die gefundene Spalte kaum Nummern, entscheidet der Inhalt: die Spalte, in der
                // in mindestens einem Viertel der Zeilen eine eigene Nummer steht und die doppelt so viele hat wie die per Name gefundene.
                var any = AnyNumberColumn(header, data, st);
                var byContent = any.Index >= 0 && any.Index != num && any.Score >= Math.Max(3, data.Count / 4) && any.Score > 2 * named;
                if (byContent) num = any.Index;
                if (num < 0)
                {
                    // Für die Fehlermeldung: was in den Spalten steht, die nach Change-Nummer aussehen.
                    diag ??= string.Join("; ", header.Select((x, i) => (Name: TableReader.OneLine(x), i))
                        .Where(x => ChangeCols.Concat(IncidentCols).Concat(ProblemCols).Any(n => x.Name.Contains(n, StringComparison.OrdinalIgnoreCase)))
                        .Take(4).Select(x => $"«{x.Name}»: " + string.Join(", ", data.Take(3).Select(r => x.i < r.Length ? "«" + (r[x.i].Length > 30 ? r[x.i][..30] : r[x.i]) + "»" : "«»"))));
                    continue;
                }
                if (info is not null)
                {
                    info.Sheet = t.Name; info.HeaderRow = skip < 0 ? 1 : skip + 2;
                    var nn = num < header.Length ? TableReader.OneLine(header[num]) : "";
                    info.NumberColumn = byContent ? $"{(nn.Length > 0 ? nn : "ohne Namen")}, Spalte {num + 1}, nach Inhalt erkannt" : nn;
                    info.StatusColumn = TableReader.OneLine(header[st]);
                    info.KindReason = reason;
                }
                return (kind, ReadRows(header, data, num, st, info));
            }
        }
        var first = tables.FirstOrDefault();
        var seen = first is null ? "" : " Gefundene Spalten im ersten Blatt: " + string.Join(", ", first.Header.Take(12).Select(TableReader.OneLine)) + (first.Header.Length > 12 ? " …" : "") + ".";
        throw new ImportException("Keine Spalten für Change-Nummer und Status gefunden. Erwartet werden Überschriften wie «Change» oder «ChangeNumber» und «Status», darunter Zeilen mit einer Nummer pro Zelle."
            + (string.IsNullOrEmpty(diag) ? seen : " Gelesene Werte: " + diag + "."));
    }

    private static List<HeatChange> ReadRows(string[] header, IEnumerable<string[]> rows, int num, int st, HeatReadInfo? info)
    {
        var subj = Find(header, SubjectCols);
        if (info is not null) info.SubjectColumn = subj >= 0 ? TableReader.OneLine(header[subj]) : "";
        var names = header.Select((x, i) => TableReader.OneLine(x) is { Length: > 0 } n ? n : $"Spalte {i + 1}").ToArray();
        string Col(int i) => i >= 0 && i < names.Length ? names[i] : $"Spalte {i + 1}";
        // Alle übrigen Spalten kommen als «Weitere Angaben» mit, gleichnamige nur einmal.
        var extraCols = Enumerable.Range(0, names.Length).Where(i => i != num && i != st && i != subj)
            .GroupBy(i => names[i], StringComparer.OrdinalIgnoreCase).Select(g => g.First()).Take(MaxExtraColumns).ToArray();
        var list = new Dictionary<string, HeatChange>();
        foreach (var row in rows)
        {
            string C(int i) => i >= 0 && i < row.Length ? row[i].Trim() : "";
            var numbers = System.Text.RegularExpressions.Regex.Matches(C(num), @"\d{3,10}").Select(m => m.Value.TrimStart('0')).Where(n => n.Length > 0).Distinct().ToArray();
            if (info is not null) info.Rows++;
            if (numbers.Length != 1) { if (info is not null) info.NoNumber++; continue; }
            if (C(st).Length == 0) { if (info is not null) info.NoStatus++; continue; }
            if (info is not null && list.ContainsKey(numbers[0])) info.Duplicates++;
            var extra = new Dictionary<string, string>();
            foreach (var i in extraCols)
                if (C(i) is { Length: > 0 } v) extra[names[i]] = v.Length > MaxExtraValue ? v[..MaxExtraValue] : v;
            var subject = C(subj);
            // Heat schreibt einen Change mehrfach, wenn er z. B. mehrere Abstimmungen («Voted On/By») hat.
            // Diese Zeilen werden zusammengeführt: verschiedene Werte einer Spalte stehen untereinander.
            if (list.TryGetValue(numbers[0], out var prev))
            {
                foreach (var (k, v) in prev.Extra!)
                    if (!extra.TryGetValue(k, out var nv)) extra[k] = v;
                    else if (nv != v && !v.Split('\n').Contains(nv)) { var j = v + "\n" + nv; extra[k] = j.Length > MaxExtraValue ? j[..MaxExtraValue] : j; }
                    else extra[k] = v;
                if (subject.Length == 0) subject = prev.Subject;
            }
            list[numbers[0]] = new HeatChange(numbers[0], C(st).Length > 100 ? C(st)[..100] : C(st), subject, extra);
        }
        if (list.Count == 0) throw new ImportException($"Die Datei enthält keine Zeile mit Ticketnummer und Status (Nummer gesucht in «{Col(num)}», Status in «{Col(st)}»).");
        return list.Values.ToList();
    }
}
