using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http.Features;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record AppIn(string? Name, string? Customer, string? Version, string? Owner, string? Criticality, string? Status,
    string? Vendor, string? DataClass, string? OperatingHours, string? Description, Dictionary<string, string>? Extra,
    // Stempel des Stands, der bearbeitet wurde (siehe EditStamp). null: ohne Prüfung.
    string? Stamp = null);

public sealed record AppVersionIn(long AppId, string? Version);

/// <summary>Applikationen eines Release. <c>Versions</c>: neue Version je neu verknüpfter Applikation (leer: Version ändert sich nicht).</summary>
public sealed record AppLinksIn(long[]? AppIds, AppVersionIn[]? Versions = null);

public sealed record NewVersionIn(string? Version);

public sealed record AppRecurringIn(bool Recurring);

/// <summary>Applikationsliste: lesen, pflegen, aus Dateien importieren und mit Releases verknüpfen.</summary>
public static class AppApi
{
    private sealed record Linked(long AppId, long Id, string Name, string Status, string Planned);

    private static ILookup<long, Linked> Links(Db db) => db.Query(
        "SELECT ra.app_id, r.id, r.name, r.status, r.planned FROM release_apps ra JOIN releases r ON r.id=ra.release_id ORDER BY r.planned DESC, r.id DESC",
        r => new Linked(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4))).ToLookup(x => x.AppId);

    private static HashSet<long> Recurring(Db db) => db.Query("SELECT id FROM applications WHERE recurring=1", r => r.GetInt64(0)).ToHashSet();

    private static Dictionary<long, (string Until, string Reason)> Holds(Db db) => db.Query("SELECT id, hold_until, hold_reason FROM applications WHERE hold_until>=$a",
        r => (r.GetInt64(0), r.GetString(1), r.GetString(2)), AppClock.TodayIso).ToDictionary(x => x.Item1, x => (x.Item2, x.Item3));

    private static object Dto(AppRecord a, IEnumerable<Linked> releases, bool recurring, (string Until, string Reason) hold = default,
        string target = "", string newVersion = "")
    {
        var today = AppClock.TodayIso;
        var rel = releases.ToList();
        return new
        {
            a.Id, recurring, holdUntil = hold.Until ?? "", holdReason = hold.Reason ?? "", name = a.F["name"], customer = a.F["customer"], version = a.F["version"], owner = a.F["owner"], criticality = a.F["criticality"],
            status = a.F["status"], vendor = a.F["vendor"], dataClass = a.F["data_class"], operatingHours = a.F["operating_hours"],
            description = a.F["description"], extra = a.Extra.Select(e => new { key = e.Key, value = e.Value }), a.Origin, a.UpdatedAt, a.UpdatedBy, stamp = EditStamp.Of(a),
            // Woher die aktuelle Version stammt: «Release «Mai»» (mit Verweis, solange es das Release gibt), Inventar, Import oder von Hand.
            versionFrom = a.VersionFrom, versionAt = a.VersionAt, versionReleaseId = a.VersionReleaseId,
            // Zielversion des Namens (zum Vorbelegen der neuen Version) und, in einem Release, die dort festgehaltene neue Version.
            target, newVersion,
            releases = rel.Select(r => new { r.Id, r.Name, r.Status, r.Planned }),
            nextRelease = rel.Where(r => string.CompareOrdinal(r.Planned, today) >= 0).OrderBy(r => r.Planned).Select(r => r.Planned).FirstOrDefault() ?? "",
        };
    }

    private static Dictionary<string, string> Fields(AppIn a) => new()
    {
        ["name"] = a.Name?.Trim() ?? "", ["customer"] = a.Customer?.Trim() ?? "", ["version"] = a.Version?.Trim() ?? "",
        ["owner"] = a.Owner?.Trim() ?? "", ["criticality"] = a.Criticality?.Trim() ?? "", ["status"] = a.Status is { Length: > 0 } s ? s.Trim() : "Aktiv",
        ["vendor"] = a.Vendor?.Trim() ?? "", ["data_class"] = a.DataClass?.Trim() ?? "", ["operating_hours"] = a.OperatingHours?.Trim() ?? "",
        ["description"] = a.Description?.Trim() ?? "",
    };

    private static Dictionary<string, string> ExtraOf(AppIn a) =>
        (a.Extra ?? []).Where(e => e.Key.Trim().Length > 0 && (e.Value ?? "").Trim().Length > 0)
            .GroupBy(e => e.Key.Trim()).ToDictionary(g => g.Key, g => g.Last().Value.Trim());

    /// <summary>Neue Versionen aus der Anfrage, geprüft. Fehlermeldung oder null.</summary>
    private static (Dictionary<long, string> Map, string? Error) NewVersions(AppVersionIn[]? input)
    {
        var map = new Dictionary<long, string>();
        foreach (var v in input ?? [])
        {
            var text = (v.Version ?? "").Trim();
            if (text.Length > VersionTakeover.MaxVersion) return (map, $"Version ist länger als {VersionTakeover.MaxVersion} Zeichen.");
            if (text.Length > 0) map[v.AppId] = text;
        }
        return (map, null);
    }

    private static bool Exists(Db.Tx tx, string name, string customer, long exceptId) => Apps.All(tx)
        .Any(x => x.Id != exceptId && x.Key == Apps.Key(name, customer));

    /// <summary>
    /// Mit einer Applikation verschwinden auch ihre Verknüpfungen und Versionen in den Releases. Freigegebene und archivierte
    /// Releases (und solche mit beantragter Löschung) bleiben, wie sie freigegeben wurden: Dann wird nicht gelöscht.
    /// Gibt den Grund zurück oder null.
    /// </summary>
    internal static string? DeleteBlocked(Db.Tx tx, long appId)
    {
        var rels = tx.Read(
            "SELECT r.name FROM release_apps ra JOIN releases r ON r.id=ra.release_id WHERE ra.app_id=$a AND (r.status=$b OR r.archived_at<>'' OR r.delete_requested_by<>'') ORDER BY r.id",
            r => r.GetString(0), appId, Statuses.Approved);
        if (rels.Count == 0) return null;
        var list = string.Join(", ", rels.Take(5).Select(n => "«" + n + "»")) + (rels.Count > 5 ? " und weitere" : "");
        return $"Die Applikation gehört zu freigegebenen oder archivierten Releases ({list}) und lässt sich deshalb nicht löschen. Stattdessen den Status auf «Ausser Betrieb» setzen oder sie zuerst aus dem Release entfernen.";
    }

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/apps", (Db db) =>
        {
            var links = Links(db); var rec = Recurring(db); var holds = Holds(db); var targets = Rollouts.Targets(db);
            return Apps.All(db).Select(a => Dto(a, links[a.Id], rec.Contains(a.Id), holds.GetValueOrDefault(a.Id), targets.GetValueOrDefault(a.Name.Trim())?.Version ?? ""));
        });

        app.MapGet("/api/apps/{id:long}", (long id, Db db) =>
            Apps.Get(db, id) is { } a ? Results.Ok(Dto(a, Links(db)[id], Recurring(db).Contains(id), Holds(db).GetValueOrDefault(id))) : Results.NotFound());

        // Export der angezeigten Liste (gleicher Filter wie die Seite) als Excel oder PDF. Darf, wer die Liste sieht.
        app.MapGet("/api/apps/export", (string? format, string? q, string? customer, bool? retired, ClaimsPrincipal u, Db db, HttpContext ctx) =>
        {
            // Der Abruf schreibt in den Audit-Trail. Eine fremde Seite darf ihn darum nicht auslösen (GET ist sonst vom CSRF-Schutz ausgenommen).
            if (ctx.Request.Headers["Sec-Fetch-Site"].ToString() is { Length: > 0 } site && site is not ("same-origin" or "none"))
                return Http.Fail(403, "Der Export kann nur aus Release Master heraus abgerufen werden.");
            var kind = (format ?? "").Trim().ToLowerInvariant();
            if (kind is not ("xlsx" or "pdf")) return Results.BadRequest("Format muss xlsx oder pdf sein.");
            var filter = new AppFilter(Cut(q ?? ""), Cut(customer ?? ""), retired ?? false);
            var apps = filter.Apply(Apps.All(db));
            var bytes = kind == "xlsx" ? AppExport.Xlsx(apps) : AppExport.Pdf(apps, filter, u.Display());
            db.Write(tx =>
            {
                tx.Audit(u.Login(), "Applikationsliste exportiert", $"{(kind == "xlsx" ? "Excel" : "PDF")}, {apps.Count} Applikationen, {filter.Describe()}");
                return 0;
            });
            return Results.File(bytes, kind == "xlsx" ? "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" : "application/pdf",
                AppExport.FileName(filter, kind));
        });

        app.MapPost("/api/apps", (AppIn input, ClaimsPrincipal u, Db db) =>
        {
            var f = Fields(input); var extra = ExtraOf(input);
            if (Apps.Check(f, extra) is { } bad) return Results.BadRequest(bad);
            return db.Write(tx =>
            {
                if (Exists(tx, f["name"], f["customer"], 0)) return Http.Fail(409, "Diese Applikation gibt es für diesen Kunden schon.");
                var id = Apps.Insert(tx, f, extra, $"Von Hand erfasst am {AppClock.Now:dd.MM.yyyy} durch {u.Display()}", u.Login(), Apps.FromHand);
                tx.Audit(u.Login(), "Applikation erfasst", $"#{id} {f["name"]} ({(f["customer"].Length > 0 ? f["customer"] : "ohne Kunde")})");
                return Results.Ok(new { id });
            });
        }).RequireAuthorization(Roles.Author);

        app.MapPut("/api/apps/{id:long}", (long id, AppIn input, ClaimsPrincipal u, Db db) =>
        {
            var f = Fields(input); var extra = ExtraOf(input);
            if (Apps.Check(f, extra) is { } bad) return Results.BadRequest(bad);
            return db.Write(tx =>
            {
                var old = Apps.All(tx).FirstOrDefault(x => x.Id == id);
                if (old is null) return Results.NotFound();
                if (!EditStamp.Fits(input.Stamp, EditStamp.Of(old))) return EditStamp.Conflict("Die Applikation", old.UpdatedBy);
                if (Exists(tx, f["name"], f["customer"], id)) return Http.Fail(409, "Diese Applikation gibt es für diesen Kunden schon.");
                var changed = Apps.Fields.Where(x => old.F[x.Column] != f[x.Column]).Select(x => $"{x.Label}: {old.F[x.Column]} → {f[x.Column]}").ToList();
                if (Apps.ExtraJson(old.Extra) != Apps.ExtraJson(extra)) changed.Add("Weitere Angaben");
                if (changed.Count == 0) return Results.Ok();
                Apps.Update(tx, id, f, extra, old.Origin.StartsWith("Von Hand", StringComparison.Ordinal) ? old.Origin : old.Origin + $" · bearbeitet am {AppClock.Now:dd.MM.yyyy}", u.Login(), Apps.FromHand);
                // Name, Version und Verantwortliche stehen in der nächsten versiegelten Fassung: Wer sie ändert, hat an den
                // offenen Releases mit dieser Applikation mitgeschrieben.
                foreach (var rel in tx.Read("SELECT r.id FROM release_apps ra JOIN releases r ON r.id=ra.release_id WHERE ra.app_id=$a AND r.status<>$b AND r.archived_at=''",
                    r => r.GetInt64(0), id, Statuses.Approved))
                    EntryApi.ReleaseAuthor(tx, rel, u.Login());
                tx.Audit(u.Login(), "Applikation geändert", $"#{id} {f["name"]}: {string.Join("; ", changed)}");
                return Results.Ok();
            });
        }).RequireAuthorization(Roles.Author);

        // «Immer dabei»: die Applikation wird bei jedem neuen Release ihres Kunden automatisch verknüpft. Bestehende Releases bleiben unverändert.
        app.MapPut("/api/apps/{id:long}/recurring", (long id, AppRecurringIn input, ClaimsPrincipal u, Db db) => db.Write(tx =>
        {
            var row = tx.Read("SELECT name, customer, recurring FROM applications WHERE id=$a", r => (Name: r.GetString(0), Customer: r.GetString(1), On: r.GetInt64(2) == 1), id).FirstOrDefault();
            if (row.Name is null) return Results.NotFound();
            if (input.Recurring && row.Customer.Length == 0) return Results.BadRequest("«Immer dabei» braucht einen Kunden. Tragen Sie zuerst den Kunden der Applikation ein.");
            if (row.On == input.Recurring) return Results.Ok();
            tx.Exec("UPDATE applications SET recurring=$a WHERE id=$b", input.Recurring ? 1 : 0, id);
            tx.Audit(u.Login(), input.Recurring ? "Applikation «Immer dabei» gesetzt" : "Applikation «Immer dabei» entfernt", $"#{id} {row.Name} ({row.Customer})");
            return Results.Ok();
        })).RequireAuthorization(Roles.Author);

        app.MapDelete("/api/apps/{id:long}", (long id, ClaimsPrincipal u, Db db) => db.Write(tx =>
        {
            var name = tx.Scalar("SELECT name FROM applications WHERE id=$a", id) as string;
            if (name is null) return Results.NotFound();
            if (DeleteBlocked(tx, id) is { } why) return Http.Fail(409, why);
            tx.Exec("DELETE FROM applications WHERE id=$a", id);
            tx.Audit(u.Login(), "Applikation gelöscht", $"#{id} {name}");
            return Results.Ok();
        })).RequireAuthorization(Roles.Admin);

        // Löscht mehrere Applikationen auf einmal (Aufräumen nach einem Import). Ein Audit-Eintrag für alle.
        app.MapPost("/api/apps/delete", (AppLinksIn body, ClaimsPrincipal u, Db db) => db.Write(tx =>
        {
            var ids = (body.AppIds ?? []).Distinct().ToList();
            if (ids.Count == 0) return Results.BadRequest(new { error = "Keine Applikation ausgewählt." });
            var names = new List<string>();
            var blocked = new List<string>();
            foreach (var id in ids)
            {
                if (tx.Scalar("SELECT name FROM applications WHERE id=$a", id) is not string name) continue;
                if (DeleteBlocked(tx, id) is not null) { blocked.Add(name); continue; }
                tx.Exec("DELETE FROM applications WHERE id=$a", id);
                names.Add($"#{id} {name}");
            }
            if (names.Count > 0)
                tx.Audit(u.Login(), "Applikationen gelöscht", $"{names.Count}: " + string.Join(", ", names));
            return Results.Ok(new { deleted = names.Count, blocked });
        })).RequireAuthorization(Roles.Admin);

        // Liest alle Tabellen einer Datei und schlägt je Tabelle eine Zuordnung vor (gemerkte Vorlage zuerst).
        app.MapPost("/api/apps/import/read", async (string? name, HttpContext ctx, Db db) =>
        {
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest("Dateiname fehlt");
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } f) f.MaxRequestBodySize = AdminApi.ImportMaxBytes;
            using var ms = new MemoryStream();
            try { await ctx.Request.Body.CopyToAsync(ms); }
            catch (BadHttpRequestException) { return Results.BadRequest("Die Datei ist grösser als 20 MB."); }
            if (ms.Length == 0) return Results.BadRequest("Die Datei ist leer.");
            var hash = Convert.ToHexString(SHA256.HashData(ms.ToArray()));
            ms.Position = 0;
            var file = Path.GetFileName(name);
            try
            {
                var tables = TableReader.Read(file, ms);
                return Results.Ok(new
                {
                    file, hash, choices = AppImport.Choices,
                    customers = Customers(db),
                    tables = tables.Select(t =>
                    {
                        var template = AppImport.Template(db, t.Header);
                        var suggest = AppImport.Suggest(t.Header);
                        return new
                        {
                            t.Name, t.Header, t.Rows, t.Lines, t.HeaderCells, guess = AppImport.Guess(t), template = template is not null,
                            mapping = t.Header.Select((_, i) => new { field = template?[i] ?? suggest[i].Field, sure = template is not null || suggest[i].Sure }),
                        };
                    }),
                });
            }
            catch (ImportException e) { return Results.BadRequest(e.Message); }
        }).RequireAuthorization(Roles.Author);

        app.MapPost("/api/apps/import/preview", (ImportRequest r, Db db) =>
        {
            try { return Results.Ok(AppImport.Preview(db, Clean(r))); }
            catch (ImportException e) { return Results.BadRequest(e.Message); }
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(AdminApi.ImportMaxBytes)).RequireAuthorization(Roles.Author);

        app.MapPost("/api/apps/import/commit", (ImportRequest r, ClaimsPrincipal u, Db db) =>
        {
            try { return Results.Ok(AppImport.Commit(db, Clean(r), u.Login())); }
            catch (ImportException e) { return Results.BadRequest(e.Message); }
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(AdminApi.ImportMaxBytes)).RequireAuthorization(Roles.Author);

        app.MapGet("/api/releases/{id:long}/apps", (long id, Db db) =>
        {
            if (ReleaseApi.Get(db, id) is null) return Results.NotFound();
            var ids = db.Query("SELECT app_id, new_version FROM release_apps WHERE release_id=$a", r => (r.GetInt64(0), r.GetString(1)), id).ToDictionary(x => x.Item1, x => x.Item2);
            var links = Links(db); var rec = Recurring(db); var targets = Rollouts.Targets(db);
            return Results.Ok(Apps.All(db).Where(a => ids.ContainsKey(a.Id))
                .Select(a => Dto(a, links[a.Id], rec.Contains(a.Id), default, targets.GetValueOrDefault(a.Name.Trim())?.Version ?? "", ids[a.Id])));
        });

        app.MapPut("/api/releases/{id:long}/apps", (long id, AppLinksIn input, ClaimsPrincipal u, Db db) => db.Write(tx =>
        {
            if (tx.Scalar("SELECT name FROM releases WHERE id=$a", id) is not string release) return Results.NotFound();
            var (versions, verr) = NewVersions(input.Versions);
            if (verr is not null) return Results.BadRequest(verr);
            var wanted = (input.AppIds ?? []).Distinct().ToHashSet();
            var all = Apps.All(tx).ToDictionary(a => a.Id);
            if (wanted.Any(w => !all.ContainsKey(w))) return Results.BadRequest("Unbekannte Applikation");
            var current = tx.Read("SELECT app_id FROM release_apps WHERE release_id=$a", r => r.GetInt64(0), id).ToHashSet();
            var add = wanted.Except(current).ToList();
            var remove = current.Except(wanted).ToList();
            // Ein Release zeigt nur Applikationen seines Kunden (schon verknüpfte bleiben, bis man sie entfernt).
            var relCustomer = (tx.Scalar("SELECT customer FROM releases WHERE id=$a", id) as string ?? "").Trim();
            if (relCustomer.Length > 0 && add.FirstOrDefault(a => !string.Equals(all[a].Customer.Trim(), relCustomer, StringComparison.OrdinalIgnoreCase)) is var bad && bad != 0)
                return Results.BadRequest($"«{all[bad].Name}» gehört zu {(all[bad].Customer.Length > 0 ? all[bad].Customer : "keinem Kunden")}, das Release zu {relCustomer}.");
            foreach (var a in add) tx.Exec("INSERT INTO release_apps(release_id, app_id, new_version) VALUES($a,$b,$c)", id, a, versions.GetValueOrDefault(a, ""));
            foreach (var a in remove) tx.Exec("DELETE FROM release_apps WHERE release_id=$a AND app_id=$b", id, a);
            // Die Applikationen gehören zur freigegebenen Fassung: wie bei einem Eintrag braucht die Änderung ein neues Go.
            if (add.Count + remove.Count > 0) { EntryApi.Reopen(tx, id, u.Login()); EntryApi.ReleaseAuthor(tx, id, u.Login()); }
            if (add.Count + remove.Count > 0)
                tx.Audit(u.Login(), "Applikationen verknüpft", $"Release #{id} {release}: " + string.Join("; ",
                    add.Select(a => "+ " + all[a].Name + (versions.TryGetValue(a, out var nv) ? $" (neu {nv})" : "")).Concat(remove.Select(a => "− " + (all.TryGetValue(a, out var x) ? x.Name : "#" + a)))));
            return Results.Ok();
        })).RequireAuthorization(Roles.Author);

        // Mehrere Applikationen aus der Liste zu einem Release hinzufügen (ohne die übrigen Verknüpfungen anzufassen).
        // Archivierte Releases blockt der ArchiveGuard; ein freigegebenes Release wird wieder geöffnet.
        app.MapPost("/api/releases/{id:long}/apps/add", (long id, AppLinksIn input, ClaimsPrincipal u, Db db) => db.Write(tx =>
        {
            var rel = tx.Read("SELECT name, customer, planned FROM releases WHERE id=$a", r => (Name: r.GetString(0), Customer: r.GetString(1).Trim(), Planned: r.GetString(2)), id).FirstOrDefault();
            if (rel.Name is null) return Results.NotFound();
            var wanted = (input.AppIds ?? []).Distinct().ToList();
            if (wanted.Count == 0) return Results.BadRequest("Keine Applikation gewählt.");
            var (versions, verr) = NewVersions(input.Versions);
            if (verr is not null) return Results.BadRequest(verr);
            var all = Apps.All(tx).ToDictionary(a => a.Id);
            if (wanted.Any(w => !all.ContainsKey(w))) return Results.BadRequest("Unbekannte Applikation");
            var holdDay = rel.Planned.Length > 0 ? rel.Planned : AppClock.TodayIso;
            var holds = tx.Read("SELECT id, hold_until FROM applications WHERE hold_until<>''", r => (r.GetInt64(0), r.GetString(1))).ToDictionary(x => x.Item1, x => x.Item2);
            var current = tx.Read("SELECT app_id FROM release_apps WHERE release_id=$a", r => r.GetInt64(0), id).ToHashSet();
            var added = new List<string>(); var skipped = new List<object>();
            foreach (var w in wanted)
            {
                var a = all[w];
                string? why = null;
                if (current.Contains(w)) why = "schon im Release";
                else if (a.F.GetValueOrDefault("status", "Aktiv") != "Aktiv") why = "ausser Betrieb";
                else if (rel.Customer.Length > 0 && !string.Equals(a.Customer.Trim(), rel.Customer, StringComparison.OrdinalIgnoreCase)) why = "gehört zu " + (a.Customer.Length > 0 ? a.Customer : "keinem Kunden");
                else if (holds.TryGetValue(w, out var h) && string.CompareOrdinal(h, holdDay) >= 0) why = "gesperrt bis " + h;
                if (why is not null) { skipped.Add(new { name = a.Name, reason = why }); continue; }
                tx.Exec("INSERT INTO release_apps(release_id, app_id, new_version) VALUES($a,$b,$c)", id, w, versions.GetValueOrDefault(w, ""));
                added.Add(a.Name + (versions.TryGetValue(w, out var nv) ? $" (neu {nv})" : ""));
            }
            if (added.Count > 0)
            {
                EntryApi.Reopen(tx, id, u.Login());
                EntryApi.ReleaseAuthor(tx, id, u.Login());
                tx.Audit(u.Login(), "Applikationen verknüpft", $"Release #{id} {rel.Name}: " + string.Join("; ", added.Select(n => "+ " + n)));
            }
            return Results.Ok(new { added = added.Count, skipped });
        })).RequireAuthorization(Roles.Author);

        // Neue Version einer verknüpften Applikation ändern. Sie gehört zur freigegebenen Fassung: nach dem Go öffnet die Änderung
        // das Release wieder (wie bei einem Eintrag). Archivierte Releases blockt der ArchiveGuard.
        app.MapPut("/api/releases/{id:long}/apps/{appId:long}/version", (long id, long appId, NewVersionIn input, ClaimsPrincipal u, Db db) => db.Write(tx =>
        {
            var v = (input.Version ?? "").Trim();
            if (v.Length > VersionTakeover.MaxVersion) return Results.BadRequest($"Version ist länger als {VersionTakeover.MaxVersion} Zeichen.");
            if (tx.Scalar("SELECT name FROM releases WHERE id=$a", id) is not string release) return Results.NotFound();
            if (tx.Scalar("SELECT new_version FROM release_apps WHERE release_id=$a AND app_id=$b", id, appId) is not string old)
                return Results.BadRequest("Diese Applikation gehört nicht zum Release.");
            if (old.Trim() == v) return Results.Ok();
            tx.Exec("UPDATE release_apps SET new_version=$a WHERE release_id=$b AND app_id=$c", v, id, appId);
            EntryApi.Reopen(tx, id, u.Login());
            EntryApi.ReleaseAuthor(tx, id, u.Login());
            // Schon übernommen: die korrigierte Version muss nach dem neuen Go wieder übernommen werden können.
            tx.Exec("UPDATE releases SET versions_at='', versions_by='' WHERE id=$a AND versions_at<>''", id);
            var name = tx.Scalar("SELECT name FROM applications WHERE id=$a", appId) as string ?? "#" + appId;
            tx.Audit(u.Login(), "Neue Version festgehalten", $"Release #{id} {release}: {name} {(old.Length > 0 ? old : "keine")} → {(v.Length > 0 ? v : "keine")}");
            return Results.Ok();
        })).RequireAuthorization(Roles.Author);

        // Versionsverlauf einer Applikation: wer, wann, von → nach, woher.
        app.MapGet("/api/apps/{id:long}/versions", (long id, Db db) => db.Query("""
            SELECT from_version, to_version, source, changed_at, changed_by, release_id FROM app_versions WHERE app_id=$a ORDER BY id DESC LIMIT 50
            """, r => new { from = r.GetString(0), to = r.GetString(1), source = r.GetString(2), at = r.GetString(3), by = r.GetString(4), releaseId = r.GetInt64(5) }, id));
    }

    /// <summary>Kunden aus Releases und Applikationen, für die Auswahl «Kunde für Zeilen ohne Kunden-Spalte».</summary>
    private static List<string> Customers(Db db) => db.Query(
        "SELECT customer FROM releases WHERE customer<>'' UNION SELECT customer FROM applications WHERE customer<>'' ORDER BY 1",
        r => r.GetString(0)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static string Cut(string s) => s.Length > 200 ? s[..200] : s;

    internal static ImportRequest Clean(ImportRequest r) => r with
    {
        File = Cut(Path.GetFileName(r.File ?? "")), Table = Cut(r.Table ?? ""), Header = (r.Header ?? []).Select(x => x ?? "").ToArray(),
        // Leere Zeilen und Zellen aus dem Browser (null) gelten als leer, statt die Anfrage mit einem Fehler 500 abzubrechen.
        Rows = (r.Rows ?? []).Select(x => (x ?? []).Select(v => v ?? "").ToArray()).ToList(), Lines = r.Lines ?? [],
        Mapping = (r.Mapping ?? []).Select(x => x ?? "").ToArray(), DefaultCustomer = r.DefaultCustomer ?? "", FileHash = Limits.Sha256(r.FileHash),
    };
}
