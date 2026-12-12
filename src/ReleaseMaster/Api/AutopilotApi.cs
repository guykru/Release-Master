using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record AutopilotApplyIn(string[]? Keys);
public sealed record ConfirmIn(long? Rev, string[]? Accept);

/// <summary>Autopilot (Entwurf zusammenstellen), Bestätigen im Stapel und Soll/Ist nach dem Go-Live.</summary>
public static class AutopilotApi
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Spalte in der Tabelle entries für ein Feld aus Prefill.</summary>
    private static readonly Dictionary<string, string> Column = new()
    {
        ["title"] = "title", ["description"] = "description", ["category"] = "category", ["reference"] = "reference", ["owner"] = "owner",
        ["testEvidence"] = "test_evidence", ["rollback"] = "rollback", ["impactLevel"] = "impact_level", ["downtime"] = "downtime", ["impact"] = "impact",
    };

    private static Dictionary<string, string> Current(Entry e) => new()
    {
        ["title"] = e.Title, ["description"] = e.Description, ["category"] = e.Category, ["reference"] = e.Reference, ["owner"] = e.Owner,
        ["testEvidence"] = e.TestEvidence, ["rollback"] = e.Rollback, ["impactLevel"] = e.ImpactLevel, ["downtime"] = e.Downtime, ["impact"] = e.Impact,
    };

    /// <summary>Eine Karte im Stapel: was der Autopilot eingesetzt hat, was er noch vorschlägt, was fehlt.</summary>
    private static object Card(Db db, Entry e)
    {
        var proposals = Prefill.ForEntry(db, e.Id, e.ReleaseId, Current(e));
        var gaps = Completeness.Gaps(e);
        var fields = new List<object>
        {
            new { k = "Art", v = e.Category, missing = false },
            new { k = "Verantwortlich", v = e.Owner, missing = e.Owner.Length == 0 },
            new { k = "Testnachweis", v = e.TestEvidence, missing = e.TestEvidence.Length == 0 },
            new { k = "Rollback", v = e.Rollback, missing = e.Rollback.Length == 0 },
            new { k = "Risiko", v = e.Risk, missing = false },
        };
        var questions = new List<string>();
        foreach (var p in proposals) questions.Add($"{p.Label} übernehmen: «{p.Value}» ({p.From})?");
        foreach (var g in gaps.Where(g => !proposals.Any(p => p.Label == g || (g == Completeness.Owner && p.Field == "owner")
                     || (g == Completeness.Test && p.Field == "testEvidence") || (g == Completeness.Rollback && p.Field == "rollback"))))
            questions.Add($"{g} fehlt noch: bitte im Eintrag ergänzen.");
        if (questions.Count == 0) questions.Add("Alles ausgefüllt. Stimmt der Vorschlag so?");
        return new
        {
            e.Id, e.Rev, e.Title, e.Reference, e.Impact, e.Description, e.Origin, risk = e.Risk, gaps, fields, questions,
            proposals = proposals.Select(p => new { p.Field, p.Label, p.Value, p.Source, p.From }),
        };
    }

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/releases/{id:long}/autopilot", (long id, Db db) =>
        {
            var r = ReleaseApi.Get(db, id);
            if (r is null) return Results.NotFound();
            var plan = Autopilot.Plan(db, id);
            var at = db.Query("SELECT autopilot FROM releases WHERE id=$a", x => x.GetString(0), id).First();
            return Results.Ok(new
            {
                from = plan.From, to = plan.To, lastRun = at, notes = plan.Notes,
                sources = plan.Proposals.GroupBy(p => p.Source).Select(g => new { source = g.Key, count = g.Count() }),
                proposals = plan.Proposals.Select(p => new { p.Key, p.Kind, p.Source, p.Title, p.Detail, open = p.Open, complete = p.Open.Length == 0 }),
            });
        });

        app.MapPost("/api/releases/{id:long}/autopilot", (long id, AutopilotApplyIn? input, ClaimsPrincipal u, Db db) =>
        {
            var r = ReleaseApi.Get(db, id);
            if (r is null) return Results.NotFound();
            if (db.Query("SELECT archived_at FROM releases WHERE id=$a", x => x.GetString(0), id).First().Length > 0) return Http.Fail(409, "Das Release ist archiviert.");
            if (r.Status == Statuses.Approved) return Http.Fail(409, "Das Release ist freigegeben. Neue Einträge öffnen es wieder; bitte einzeln ergänzen.");
            var keys = input?.Keys?.Where(k => !string.IsNullOrWhiteSpace(k)).Take(500).ToArray();
            var ids = Autopilot.Apply(db, id, keys, u.Login());
            return Results.Ok(new { created = ids });
        }).RequireAuthorization(Roles.Author);

        // Stapel «Nur bestätigen»: unbestätigte Vorschläge des Autopiloten, einer nach dem anderen.
        app.MapGet("/api/releases/{id:long}/confirm", (long id, Db db) =>
        {
            if (ReleaseApi.Get(db, id) is null) return Results.NotFound();
            var entries = ReleaseApi.Entries(db, id);
            var auto = entries.Where(e => e.Origin.Length > 0).ToList();
            return Results.Ok(new
            {
                total = auto.Count, confirmed = auto.Count(e => !e.Unconfirmed),
                cards = auto.Where(e => e.Unconfirmed).OrderBy(e => Completeness.Gaps(e).Length).ThenBy(e => e.Id).Select(e => Card(db, e)),
            });
        });

        app.MapPost("/api/entries/{id:long}/confirm", (long id, ConfirmIn input, ClaimsPrincipal u, Db db) =>
        {
            var user = u.Login();
            return db.Write(tx =>
            {
                var e = tx.Read($"SELECT {Entry.Columns} FROM entries WHERE id=$a", Entry.Read, id).FirstOrDefault();
                if (e is null) return Results.NotFound();
                if (e.Origin.Length == 0) return Http.Fail(409, "Dieser Eintrag stammt nicht vom Autopiloten.");
                if (!e.Unconfirmed) return Results.Ok(new { rev = e.Rev });
                if (input.Rev is { } rev && rev != e.Rev) return Http.Fail(409, "Der Eintrag wurde inzwischen geändert. Bitte neu laden.");
                if (e.LockedFor(user, DateTime.UtcNow)) return Http.Fail(423, $"{e.LockedBy} bearbeitet den Eintrag gerade.");
                // Nur Vorschläge für Felder, die noch leer sind, und nur aus der gleichen Regel wie im Stapel angezeigt.
                var accept = (input.Accept ?? []).Where(Column.ContainsKey).ToHashSet();
                var proposals = Prefill.ForEntry(db, e.Id, e.ReleaseId, Current(e)).Where(p => accept.Contains(p.Field)).ToList();
                foreach (var p in proposals)
                {
                    var check = Limits.Check(new EntryIn(p.Field == "category" ? p.Value : null, null, null, null, null,
                        ImpactLevel: p.Field == "impactLevel" ? p.Value : null, Downtime: p.Field == "downtime" ? p.Value : null, Rollback: p.Field == "rollback" ? p.Value : null));
                    if (check is not null) return Http.Fail(400, check);
                    tx.Exec($"UPDATE entries SET {Column[p.Field]}=$a WHERE id=$b AND {Column[p.Field]}=''", p.Value, id);
                }
                var now = DateTime.UtcNow.ToString("o");
                tx.Exec("UPDATE entries SET confirmed_by=$a, confirmed_at=$b, rev=rev+1 WHERE id=$c", user, now, id);
                // Geänderter Inhalt braucht wieder eine Prüfung durch eine zweite Person.
                if (e.Status == Statuses.Approved) tx.Exec("UPDATE entries SET status=$a WHERE id=$b", Statuses.Review, id);
                tx.InsertIgnore("authors", ["release_id", "entry_id", "user"], ["release_id", "entry_id", "user"], e.ReleaseId, id, user);
                EntryApi.Snapshot(tx, id, user);
                EntryApi.Reopen(tx, e.ReleaseId, user);
                tx.Audit(user, "Vorschlag des Autopiloten bestätigt", $"Eintrag #{id} «{e.Title}», Quelle: {e.Origin}"
                    + (proposals.Count > 0 ? "; übernommen: " + string.Join("; ", proposals.Select(p => $"{p.Label} «{p.Value}» ({p.From})")) : ""));
                return Results.Ok(new { rev = e.Rev + 1 });
            });
        }).RequireAuthorization(Roles.Author);

        // ---------- Soll/Ist ----------

        app.MapGet("/api/releases/{id:long}/verify", (long id, Db db) =>
        {
            if (ReleaseApi.Get(db, id) is null) return Results.NotFound();
            var checks = db.Query("SELECT id, ts, user, hash, content FROM release_checks WHERE release_id=$a ORDER BY id DESC", x => new
            {
                id = x.GetInt64(0), ts = x.GetString(1), user = x.GetString(2), hash = x.GetString(3),
                summary = JsonSerializer.Deserialize<VerifyResult>(x.GetString(4), Json)?.Summary ?? "",
            }, id);
            return Results.Ok(new { result = Verify.Compute(db, id), sealedChecks = checks });
        });

        // Inventar direkt im Soll/Ist hineinziehen: wird für den Kunden des Release gespeichert, dann neu verglichen.
        app.MapPost("/api/releases/{id:long}/verify/read", async (long id, string? name, ClaimsPrincipal u, HttpContext ctx, Db db) =>
        {
            var r = ReleaseApi.Get(db, id);
            if (r is null) return Results.NotFound();
            if (r.Customer.Trim().Length == 0) return Http.Fail(400, "Das Release hat keinen Kunden. Ohne Kunde lässt sich kein Inventar zuordnen.");
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } f) f.MaxRequestBodySize = AdminApi.ImportMaxBytes;
            using var ms = new MemoryStream();
            try { await ctx.Request.Body.CopyToAsync(ms); }
            catch (BadHttpRequestException) { return Http.Fail(400, "Die Datei ist grösser als 20 MB."); }
            if (ms.Length == 0) return Http.Fail(400, "Die Datei ist leer.");
            try
            {
                var bytes = ms.ToArray();
                var inv = InventoryReader.Parse(bytes);
                var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
                db.Write(tx => Autopilot.SaveSnapshot(tx, r.Customer, inv, Path.GetFileName(name ?? "inventar.json"), sha, u.Login()));
                return Results.Ok(new { result = Verify.Compute(db, id) });
            }
            catch (ImportException e) { return Http.Fail(400, e.Message); }
        }).RequireAuthorization(Roles.Author);

        // Ergebnis als Nachweis festhalten: verkettet mit dem vorherigen Abgleich, im Audit-Trail und im Nachweis-Paket.
        app.MapPost("/api/releases/{id:long}/verify/seal", (long id, ClaimsPrincipal u, Db db) =>
        {
            // Als Nachweis versiegeln Prüfer oder Freigeber, nicht wer nur die Einträge geschrieben hat.
            if (!u.IsInRole(Roles.Reviewer) && !u.IsInRole(Roles.Approver)) return Http.Fail(403, "Soll/Ist versiegeln dürfen Prüfer und Freigeber.");
            var r = ReleaseApi.Get(db, id);
            if (r is null) return Results.NotFound();
            if ((long)db.Query("SELECT COUNT(*) FROM seals WHERE release_id=$a", x => x.GetInt64(0), id).First() == 0)
                return Http.Fail(409, "Soll/Ist gibt es erst für ein freigegebenes und versiegeltes Release.");
            var result = Verify.Compute(db, id);
            if (result.Servers.Count == 0) return Http.Fail(409, "Noch kein Inventar nach dem Go-Live. Zuerst das Inventar der Server einlesen.");
            var content = JsonSerializer.Serialize(result, Json);
            return db.Write(tx =>
            {
                // Kette pro Release: im Nachweis-Paket lässt sie sich ohne andere Kunden nachrechnen.
                var prev = tx.Scalar("SELECT hash FROM release_checks WHERE release_id=$a ORDER BY id DESC LIMIT 1", id) as string ?? "";
                var ts = DateTime.UtcNow.ToString("o");
                var hash = Seal.Hash(prev, content);
                var cid = tx.Insert("INSERT INTO release_checks(release_id, ts, user, content, hash, prev_hash) VALUES($a,$b,$c,$d,$e,$f)", id, ts, u.Login(), content, hash, prev);
                tx.Audit(u.Login(), "Soll/Ist als Nachweis versiegelt", $"Release #{id} {r.Name}, Abgleich #{cid}: {result.Summary}, Prüfwert {hash}");
                return Results.Ok(new { id = cid, hash });
            });
        }).RequireAuthorization(AuthSetup.WorkPolicy);
    }
}
