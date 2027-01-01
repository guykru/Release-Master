using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record InvUpdate(long AppId, string? Version, string? Found);
public sealed record InvNew(string? Name, string? Version);
public sealed record InvCommitIn(string? File, string? Computer, string? Customer, long? ReleaseId, List<InvUpdate>? Updates, List<InvNew>? News, List<InvKb>? Kbs, string? Month);
public sealed record InvAiIn(string? Customer, List<string>? Found);

/// <summary>Inventar eines Servers (JSON) einlesen: Versionen in der Applikationsliste, Windows-Updates ins Release.</summary>
public static class InventoryApi
{
    public static void Map(WebApplication app)
    {
        app.MapPost("/api/apps/inventory/read", async (string? name, string? customer, ClaimsPrincipal u, HttpContext ctx, Db db) =>
        {
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } f) f.MaxRequestBodySize = AdminApi.ImportMaxBytes;
            using var ms = new MemoryStream();
            try { await ctx.Request.Body.CopyToAsync(ms); }
            catch (BadHttpRequestException) { return Results.BadRequest("Die Datei ist grösser als 20 MB."); }
            if (ms.Length == 0) return Results.BadRequest("Die Datei ist leer.");
            try
            {
                var inv = InventoryReader.Parse(ms.ToArray());
                var found = db.Query("SELECT id, name, customer, status FROM releases WHERE name=$a COLLATE NOCASE AND archived_at='' AND delete_requested_by='' ORDER BY id DESC LIMIT 1",
                    r => new { id = r.GetInt64(0), name = r.GetString(1), customer = r.GetString(2), status = r.GetString(3) }, inv.Release);
                var release = found.Count > 0 ? found[0] : null;
                var cust = !string.IsNullOrWhiteSpace(customer) ? customer.Trim() : release?.customer ?? "";
                var result = Compute(db, inv, cust);
                // Stand des Servers merken (gleiche Datei nur einmal): Grundlage für Autopilot und Soll/Ist nach dem Go-Live.
                // Nur für Kunden, die es gibt (Kartei, Releases oder Applikationen), damit freie Namen keine Daten anhäufen.
                Customers.Sync(db);
                if (cust.Length > 0 && cust.Length <= Limits.Name && Customers.Find(db, cust) is not null)
                {
                    var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(ms.ToArray()));
                    db.Write(tx => { return Autopilot.SaveSnapshot(tx, cust, inv, Path.GetFileName(name ?? "inventar.json"), sha, u.Login()); });
                }
                return Results.Ok(new
                {
                    file = Path.GetFileName(name ?? ""), computer = inv.Computer, timestamp = inv.Timestamp, releaseName = inv.Release, release,
                    customer = cust, customers = db.Query("SELECT DISTINCT customer FROM applications WHERE customer<>'' ORDER BY 1", r => r.GetString(0)),
                    result.Rows, result.Noise, result.Total, result.Hidden, result.Duplicates, kbs = inv.Kbs,
                });
            }
            catch (ImportException e) { return Results.BadRequest(e.Message); }
        }).RequireAuthorization(Roles.Author);

        // Zuordnung unsicherer Programme mit dem Assistenten: nur Programm- und Applikationsnamen, nie Rechnername oder Personen.
        app.MapPost("/api/apps/inventory/assist", async (InvAiIn input, ClaimsPrincipal u, Db db, Assistant a, CancellationToken ct) =>
        {
            if (!a.ImportAllowed) return Http.Fail(403, "Der Assistent beim Import ist ausgeschaltet. Ein Administrator kann ihn unter Einstellungen › Assistent einschalten.");
            var found = (input.Found ?? []).Select(x => x.Trim()).Where(x => x.Length is > 0 and <= 300).Distinct().Take(InventoryReader.MaxAsk).ToList();
            if (found.Count == 0) return Results.Ok(new { hints = Array.Empty<InvAiHint>() });
            var cust = input.Customer?.Trim() ?? "";
            var known = Apps.All(db).Where(x => cust.Length == 0 || x.Customer.Equals(cust, StringComparison.OrdinalIgnoreCase)).Select(x => x.Name).Distinct().Take(InventoryReader.MaxKnown).ToList();
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            var (system, user) = InventoryReader.AiPrompt(found, known);
            try
            {
                var hints = InventoryReader.ParseAi(await a.Complete(system, user, me.Id, 4000, ct), found, known);
                db.Write(tx => { tx.Audit(u.Login(), "Assistent genutzt", $"Inventar, Zuordnung: {found.Count} Programmnamen, {known.Count} Applikationsnamen, {a.Provider}, {a.Model}"); return 0; });
                return Results.Ok(new { hints });
            }
            catch (AssistantException x) { return Http.Fail(503, x.Message); }
        }).RequireAuthorization(Roles.Author);

        app.MapPost("/api/apps/inventory/commit", (InvCommitIn input, ClaimsPrincipal u, Db db) =>
        {
            var user = u.Login();
            var customer = (input.Customer ?? "").Trim();
            var file = Path.GetFileName(input.File ?? "");
            if (customer.Length > 200 || file.Length > 200) return Results.BadRequest("Eingabe zu lang.");
            var updates = (input.Updates ?? []).Take(2000).ToList();
            var news = (input.News ?? []).Where(n => !string.IsNullOrWhiteSpace(n.Name)).Take(2000).ToList();
            var kbs = (input.Kbs ?? []).Where(k => System.Text.RegularExpressions.Regex.IsMatch(k.Id ?? "", @"^[A-Za-z0-9]{3,20}$")).Take(200).ToList();
            return db.Write(tx =>
            {
                var all = Apps.All(tx).ToDictionary(x => x.Id);
                var today = AppClock.Now.ToString("dd.MM.yyyy");
                var origin = $"Inventar {file} · {today}";
                var changed = new List<string>();
                foreach (var up in updates)
                {
                    if (!all.TryGetValue(up.AppId, out var rec)) return tx.Abort(Results.BadRequest("Unbekannte Applikation"));
                    var v = (up.Version ?? "").Trim();
                    if (v.Length == 0 || v.Length > 200) return tx.Abort(Results.BadRequest($"Version von {rec.Name} ist leer oder zu lang."));
                    if (v == rec.F["version"]) continue;
                    var f = new Dictionary<string, string>(rec.F) { ["version"] = v };
                    Apps.Update(tx, rec.Id, f, rec.Extra, origin, user, Apps.FromInventory);
                    changed.Add($"{rec.Name}: {(rec.F["version"].Length > 0 ? rec.F["version"] : "leer")} → {v}");
                    // Neuere Version als bei allen anderen Kunden: wird Zielversion, die übrigen Kunden bekommen sie als Vorschlag.
                    if (customer.Length > 0) Rollouts.NoteVersion(tx, rec.Name, v, $"Inventar {Truncate(input.Computer)}, Kunde {customer}", user);
                    if (!string.IsNullOrWhiteSpace(up.Found) && up.Found.Length <= 300 && !up.Found.Equals(rec.Name, StringComparison.OrdinalIgnoreCase)
                        && InventoryReader.AliasKey(customer, up.Found).Length <= InventoryReader.MaxAliasKey)
                        tx.SetSetting(InventoryReader.AliasKey(customer, up.Found), rec.Id.ToString());
                }
                var added = new List<string>();
                // Dieselbe neue Applikation zweimal in einer Datei (auch nur in Gross-/Kleinschreibung verschieden) wird einmal angelegt.
                var keys = all.Values.Select(x => x.Key).ToHashSet();
                foreach (var n in news)
                {
                    var f = new Dictionary<string, string> { ["name"] = n.Name!.Trim(), ["customer"] = customer, ["version"] = (n.Version ?? "").Trim(), ["status"] = "Aktiv" };
                    if (Apps.Check(f, []) is { } bad) return tx.Abort(Results.BadRequest(bad + "."));
                    if (!keys.Add(Apps.Key(f["name"], customer))) continue;
                    Apps.Insert(tx, f, [], origin, user, Apps.FromInventory);
                    added.Add(f["name"]);
                }
                string kbText = "";
                if (kbs.Count > 0 && input.ReleaseId is { } rid)
                {
                    // Archivierte Releases und solche mit beantragter Löschung bleiben unverändert (wie ArchiveGuard für die übrigen Schreibwege).
                    var rel = tx.Read("SELECT archived_at, delete_requested_by FROM releases WHERE id=$a", r => (Archived: r.GetString(0), Pending: r.GetString(1)), rid);
                    if (rel is [var st, ..] && st.Pending.Length > 0) return tx.Abort(Http.Fail(409, ArchiveGuard.DeletePending));
                    if (rel is [var st2, ..] && st2.Archived.Length > 0) return tx.Abort(Http.Fail(409, ArchiveGuard.Message));
                    var existing = string.Join("\n", tx.Read("SELECT description FROM entries WHERE release_id=$a", r => r.GetString(0), rid));
                    var fresh = kbs.Where(k => !existing.Contains(k.Id!, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (fresh.Count > 0)
                    {
                        var month = (input.Month ?? "").Trim(); if (month.Length > 40) month = "";
                        var e = new EntryIn("Sicherheit", ("Windows-Updates " + month).Trim(),
                            "Installierte Windows-Updates: " + string.Join(", ", fresh.Select(k => k.Id + (string.IsNullOrWhiteSpace(k.Kind) ? "" : " (" + k.Kind + ")"))) + ".",
                            "Windows Server", "");
                        if (Limits.Check(e) is { } err) return tx.Abort(Results.BadRequest(err));
                        if (EntryApi.Create(tx, rid, e, user, $"Release #{rid}, aus Inventar {file}") is null) return tx.Abort(Results.NotFound());
                        kbText = $", {fresh.Count} KBs ins Release #{rid}";
                    }
                }
                tx.Audit(user, "Inventar eingelesen",
                    $"{file}, Server {Truncate(input.Computer)}, Kunde {customer}: {changed.Count} Versionen aktualisiert, {added.Count} Applikationen aufgenommen{kbText}. "
                    + string.Join("; ", changed.Take(60)));
                return Results.Ok(new { updated = changed.Count, added = added.Count, kbs = kbText.Length > 0 });
            });
        }).RequireAuthorization(Roles.Author);
    }

    private static string Truncate(string? s) => (s ?? "").Length > 100 ? s![..100] : s ?? "";

    private static InvResult Compute(Db db, Inventory inv, string customer) =>
        InventoryReader.Compute(inv, Apps.All(db), customer, found =>
            db.Query("SELECT value FROM settings WHERE key=$a", r => r.GetString(0), InventoryReader.AliasKey(customer, found)).FirstOrDefault() is { } v && long.TryParse(v, out var id) ? id : null);
}
