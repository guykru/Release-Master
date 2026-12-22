using System.Net;
using System.Security.Claims;
using System.Text;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record ReleaseRow(long Id, string Name, string Customer, string Version, string Status, string Planned);

public sealed record DeleteReleaseIn(string? Confirm);

public static class ReleaseApi
{
    /// <summary>
    /// Entfernt ein Release mit allem, was daran hängt. Versiegelte Fassungen lassen sich nur entfernen, wenn vorher ihr
    /// Platzhalter geschrieben wurde (siehe ArchiveDeleteApi); sonst bricht die Datenbank ab. Gibt die Zahl der Einträge zurück.
    /// </summary>
    public static long Purge(Db.Tx tx, long id)
    {
        var entries = (long)tx.Scalar("SELECT COUNT(*) FROM entries WHERE release_id=$a", id)!;
        tx.Exec("DELETE FROM comments WHERE entry_id IN (SELECT id FROM entries WHERE release_id=$a)", id);
        tx.Exec("DELETE FROM seal_logos WHERE seal_id IN (SELECT id FROM seals WHERE release_id=$a)", id);
        foreach (var table in new[] { "authors", "recipients", "release_apps", "entry_history", "announcements", "golive_steps", "release_checks", "entry_files", "entries", "seals" })
            tx.Exec($"DELETE FROM {table} WHERE release_id=$a", id);
        // Verteilungen, die auf dieses Release zeigten, werden wieder offen (Auslassen gilt weiter).
        tx.Exec("DELETE FROM app_rollouts WHERE release_id=$a AND state<>$b", id, Rollouts.Skipped);
        // «Zuletzt aktualisiert in» darf nicht auf ein gelöschtes Release verweisen; der Name bleibt als Text stehen.
        tx.Exec("UPDATE applications SET version_release_id=0 WHERE version_release_id=$a", id);
        tx.Exec("UPDATE app_versions SET release_id=0 WHERE release_id=$a", id);
        tx.Exec("UPDATE app_versions SET prev_release_id=0 WHERE prev_release_id=$a", id);
        tx.Exec("DELETE FROM releases WHERE id=$a", id);
        return entries;
    }

    public static ReleaseRow? Get(Db db, long id) => db.Query(
        "SELECT id, name, customer, version, status, planned FROM releases WHERE id=$a",
        r => new ReleaseRow(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)), id).FirstOrDefault();

    public static List<Entry> Entries(Db db, long releaseId) =>
        db.Query($"SELECT {Entry.Columns} FROM entries WHERE release_id=$a ORDER BY id", Entry.Read, releaseId);

    public static string[] Authors(Db db, long releaseId) =>
        db.Query("SELECT DISTINCT user FROM authors WHERE release_id=$a ORDER BY user", r => r.GetString(0), releaseId).ToArray();

    /// <summary>Legt ein Release an, mit Applikationen, Empfängern und Vorankündigung aus der Kundenkartei und Audit-Eintrag.
    /// Die Angaben müssen vorher geprüft sein. Ohne Auswahl (<paramref name="appIds"/> null) kommen die «Immer dabei»-Applikationen mit.</summary>
    internal static long Create(Db.Tx tx, string name, string customer, string planned, long[]? appIds, string user)
    {
        // Schreibweise der Karteikarte übernehmen («acme ag» → «Acme AG»): Vergleich, Prüfer-Link und Umbenennen vergleichen genau.
        if (Customers.Find(tx, customer) is { } known) customer = known.Name;
        var rid = tx.Insert("INSERT INTO releases(name, customer, version, status, planned) VALUES($a,$b,'v0.1','Entwurf',$c)", name, customer, planned);
        // Ohne Auswahl kommen die «Immer dabei»-Applikationen des Kunden automatisch mit. Mit Auswahl gilt genau diese (nur Applikationen dieses Kunden).
        var apps = appIds is null
            ? tx.Read("SELECT id FROM applications WHERE recurring=1 AND status='Aktiv' AND customer<>'' AND customer=$a", r => r.GetInt64(0), customer)
            : appIds.Distinct().Where(id => (long)tx.Scalar("SELECT COUNT(*) FROM applications WHERE id=$a AND customer=$b", id, customer)! > 0).ToList();
        foreach (var a in apps) tx.Exec("INSERT INTO release_apps(release_id, app_id) VALUES($a,$b)", rid, a);
        // Kundenkartei: Karte anlegen, falls neu; Kontakte als Empfänger und Vorankündigung des Kunden übernehmen.
        Customers.Ensure(tx, customer);
        var card = Customers.Find(tx, customer);
        var contacts = Autopilot.AddContacts(tx, rid, card);
        if (card is { Announce.Length: > 0 }) tx.Exec("UPDATE releases SET announce=$a WHERE id=$b", card.Announce, rid);
        tx.Audit(user, "Release erstellt", $"#{rid} {name}" + (apps.Count > 0 ? $", {apps.Count} Applikationen verknüpft" : "")
            + (contacts > 0 ? $", {contacts} Empfänger aus der Kundenkartei" : ""));
        return rid;
    }

    /// <summary>Versiegelt den aktuellen Stand als neue Fassung (Prüfwert-Kette, Logo) und setzt das Release auf freigegeben.
    /// Prüfungen (Vier-Augen, Gates, Vollständigkeit) macht, wer aufruft.</summary>
    internal static (long SealId, string Version, string Hash) WriteSeal(Db.Tx tx, Db db, ReleaseRow r, List<Entry> entries, string user,
        string? exception, string? mark)
    {
        var count = (long)tx.Scalar("SELECT COUNT(*) FROM seals WHERE release_id=$a", r.Id)!;
        var version = $"v{count + 1}.0";
        var ts = AppClock.UtcNow.ToString("o");
        var content = Seal.Serialize(new SealedRelease(r.Id, r.Name, r.Customer, version, r.Planned, user, Authors(db, r.Id), ts,
            Sealed(db, entries), exception, mark, SealedApps(db, r.Id)));
        var prev = Seal.LastHash(tx);
        var hash = Seal.Hash(prev, content);
        var sid = tx.Insert("INSERT INTO seals(release_id, version, ts, approved_by, content, hash, prev_hash) VALUES($a,$b,$c,$d,$e,$f,$g)",
            r.Id, version, ts, user, content, hash, prev);
        Customers.KeepLogo(tx, sid, r.Customer);
        tx.Exec("UPDATE releases SET status=$a, version=$b, nogo_reason='' WHERE id=$c", Statuses.Approved, version, r.Id);
        ArchiveDeleteApi.DropOnSeal(tx, r, user);
        return (sid, version, hash);
    }

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/releases", (Db db) =>
        {
            // Nur was die Liste braucht (Anzahl, Risiko, Lücken), nicht alle Texte aller Einträge aller Releases.
            var entries = db.Query("SELECT release_id, impact_level, downtime, rollback, reference, test_evidence, owner FROM entries",
                r => (ReleaseId: r.GetInt64(0), Risk: Risk.Level(r.GetString(1), r.GetString(2), r.GetString(3)),
                    Gaps: new[] { r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(3) }.Count(string.IsNullOrWhiteSpace))).ToLookup(e => e.ReleaseId);
            var archived = db.Query("SELECT id FROM releases WHERE archived_at<>''", r => r.GetInt64(0)).ToHashSet();
            // Wahrheit für «löschbar»: dieselbe Regel wie DELETE (keine versiegelte Fassung, nicht freigegeben).
            var sealedIds = db.Query("SELECT DISTINCT release_id FROM seals", r => r.GetInt64(0)).ToHashSet();
            return db.Query("SELECT id, name, customer, version, status, planned FROM releases ORDER BY planned DESC, id DESC",
                r => new ReleaseRow(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)))
                .Select(r => new
                {
                    r.Id, r.Name, r.Customer, r.Version, r.Status, r.Planned,
                    archived = archived.Contains(r.Id),
                    hasSeal = sealedIds.Contains(r.Id),
                    deletable = r.Status != Statuses.Approved && !sealedIds.Contains(r.Id),
                    entries = entries[r.Id].Count(),
                    risk = Risk.Max(entries[r.Id].Select(e => e.Risk)),
                    gaps = entries[r.Id].Sum(e => e.Gaps),
                });
        });

        app.MapPost("/api/releases", (ReleaseIn input, ClaimsPrincipal u, Db d) =>
        {
            var name = input.Name?.Trim() ?? "";
            var customer = input.Customer?.Trim() ?? "";
            var planned = input.Planned ?? "";
            if (name.Length == 0) return Results.BadRequest("Name fehlt");
            if (name.Length > Limits.Name) return Results.BadRequest($"Name ist länger als {Limits.Name} Zeichen");
            if (customer.Length > Limits.Name) return Results.BadRequest($"Kunde ist länger als {Limits.Name} Zeichen");
            if (planned.Length > 0 && !DateOnly.TryParseExact(planned, "yyyy-MM-dd", out _))
                return Results.BadRequest("Einführung muss ein Datum im Format JJJJ-MM-TT sein");
            var id = d.Write(tx => Create(tx, name, customer, planned, input.AppIds, u.Login()));
            return Results.Ok(new { id });
        }).RequireAuthorization(Roles.Author);

        // Löschen nur für Entwürfe, die nie versiegelt wurden. Versiegeltes bleibt als Nachweis erhalten (archivieren statt löschen).
        app.MapDelete("/api/releases/{id:long}", (long id, [Microsoft.AspNetCore.Mvc.FromBody] DeleteReleaseIn? input, ClaimsPrincipal u, Db d) =>
        {
            if (!u.IsInRole(Roles.Author) && !u.IsInRole(Roles.Admin)) return Results.Forbid();
            return d.Write(tx =>
            {
                var r = Get(d, id);
                if (r is null) return Results.NotFound();
                if (r.Status == Statuses.Approved || (long)tx.Scalar("SELECT COUNT(*) FROM seals WHERE release_id=$a", id)! > 0)
                    return Http.Fail(409, "Dieses Release hat eine versiegelte Fassung und bleibt als Nachweis erhalten. Archivieren Sie es im Cockpit.");
                if ((input?.Confirm ?? "") != r.Name) return Results.BadRequest("Zur Bestätigung den Namen des Release genau eingeben.");
                var entries = Purge(tx, id);
                tx.Audit(u.Login(), "Release gelöscht", $"Release #{id} «{r.Name}», Kunde {(r.Customer.Length > 0 ? r.Customer : "ohne")}, {entries} Einträge");
                return Results.Ok();
            });
        }).RequireAuthorization();

        app.MapGet("/api/releases/{id:long}", (long id, Db db) =>
        {
            var r = Get(db, id);
            if (r is null) return Results.NotFound();
            var entries = Entries(db, id);
            var comments = db.Query("SELECT c.entry_id, COUNT(*) FROM comments c JOIN entries e ON e.id=c.entry_id WHERE e.release_id=$a GROUP BY c.entry_id",
                x => (x.GetInt64(0), x.GetInt64(1)), id).ToDictionary(x => x.Item1, x => x.Item2);
            return Results.Ok(new
            {
                release = r,
                risk = Risk.Max(entries.Select(e => e.Risk)),
                authors = Authors(db, id),
                authorRule = AuthorRule.Current(db),
                seals = db.Query("SELECT id, version, ts, approved_by, hash FROM seals WHERE release_id=$a ORDER BY id",
                    x => new { id = x.GetInt64(0), version = x.GetString(1), ts = x.GetString(2), approvedBy = x.GetString(3), hash = x.GetString(4) }, id),
                entries = entries.Select(e => EntryApi.Dto(e, comments.GetValueOrDefault(e.Id))),
            });
        });

        // Freigabe im Vier-Augen-Prinzip: Wer mitgeschrieben hat, darf nicht freigeben, auch nicht als Administrator.
        // Ausnahmen regelt die Einstellung «Freigabe» (AuthorRule); sie werden im Siegel und im Audit vermerkt.
        app.MapPost("/api/releases/{id:long}/approve", (long id, ApproveIn? input, ClaimsPrincipal u, Db db) =>
        {
            var user = u.Login();
            if ((input?.Reason?.Length ?? 0) > Limits.Text) return Results.BadRequest("Die Begründung ist zu lang.");
            return db.Write(tx =>
            {
                var r = Get(db, id);
                if (r is null) return Results.NotFound();
                if (r.Status == Statuses.Approved && !Workflow.OnlySimplySealed(db, id)) return Http.Fail(409, "Dieses Release ist bereits freigegeben. Eine neue Fassung entsteht erst nach einer Änderung.");
                var entries = Entries(db, id);
                if (entries.Count == 0) return Http.Fail(409, "Ein Release ohne Einträge kann nicht freigegeben werden.");
                var authors = Authors(db, id);
                string? exception = null;
                if (authors.Contains(user, StringComparer.OrdinalIgnoreCase))
                {
                    var (error, ex) = AuthorRule.Check(AuthorRule.Current(db), input?.Reason, "diesem Release");
                    if (error is not null) return Http.Fail(403, error);
                    exception = ex;
                }
                var open = entries.Where(e => e.Status != Statuses.Approved).Select(e => e.Title).ToArray();
                if (open.Length > 0) return Http.Fail(409, $"Noch nicht freigegebene Einträge: {string.Join(", ", open)}");
                var gaps = entries.Where(e => Completeness.Gaps(e).Length > 0).Select(e => e.Title).ToArray();
                if (gaps.Length > 0) return Http.Fail(409, $"Unvollständige Einträge: {string.Join(", ", gaps)}");
                var failed = CockpitApi.GatesFor(db, r, entries).Where(g => g.Active && !g.Ok).ToArray();
                if (failed.Length > 0) return Http.Fail(409, "Offene Gates: " + string.Join("; ", failed.Select(g => $"{g.Title} ({g.Detail})")));

                var (sid, version, hash) = WriteSeal(tx, db, r, entries, user, exception, null);
                if (exception is not null) tx.Audit(user, "Vier-Augen-Ausnahme", $"Release #{id} {version}: {exception}");
                var noCab = entries.Where(e => e.CabExempt).ToArray();
                if (noCab.Length > 0) tx.Audit(user, "Go mit Ausnahmen ohne CAB-Freigabe", $"Release #{id} {version}: "
                    + string.Join("; ", noCab.Select(e => $"Eintrag #{e.Id} {e.Reference} «{e.Title}»: {e.CabException.Trim()} (gesetzt von {e.CabExceptionBy})")));
                tx.Audit(user, "Release freigegeben und versiegelt", $"Release #{id} {version}, Fassung #{sid}, Prüfwert {hash}");
                return Results.Ok(new { id = sid, version, hash });
            });
        }).RequireAuthorization(Roles.Approver);

        // Einfacher Modus: Wer Autor ist, veröffentlicht selbst. Keine Gates, keine Vier-Augen-Freigabe, nur Titel und Beschreibung
        // sind Pflicht. Die Fassung wird gleich versiegelt wie eine Freigabe und trägt den Vermerk «einfacher Modus».
        app.MapPost("/api/releases/{id:long}/publish", (long id, ClaimsPrincipal u, Db db) =>
        {
            var user = u.Login();
            return db.Write(tx =>
            {
                if (!Workflow.IsSimple(db)) return Http.Fail(409, "Veröffentlichen ohne Prüfung gibt es nur im einfachen Modus.");
                var r = Get(db, id);
                if (r is null) return Results.NotFound();
                if (r.Status == Statuses.Approved) return Http.Fail(409, "Dieses Release ist bereits veröffentlicht. Eine neue Fassung entsteht erst nach einer Änderung.");
                var entries = Entries(db, id);
                if (entries.Count == 0) return Http.Fail(409, "Ein Release ohne Einträge kann nicht veröffentlicht werden.");
                if (entries.Count(e => e.Unconfirmed) is > 0 and var open)
                    return Http.Fail(409, $"{open} Vorschläge des Autopiloten sind noch nicht von einer Person bestätigt.");
                var gaps = entries.Where(e => Workflow.Gaps(e).Length > 0)
                    .Select(e => $"«{(e.Title.Length > 0 ? e.Title : "ohne Titel")}»: {string.Join(", ", Workflow.Gaps(e))} fehlt").ToArray();
                if (gaps.Length > 0) return Http.Fail(409, "Noch nicht vollständig: " + string.Join("; ", gaps));

                var (sid, version, hash) = WriteSeal(tx, db, r, entries, user, null, Workflow.SealMark);
                tx.Audit(user, "Release veröffentlicht (einfacher Modus)", $"Release #{id} {version}, Fassung #{sid}, Prüfwert {hash}");
                return Results.Ok(new { id = sid, version, hash });
            });
        }).RequireAuthorization(Roles.Author);

        app.MapGet("/api/releases/{id:long}/diff", (long id, string? @base, Db db) =>
        {
            var r = Get(db, id);
            if (r is null) return Results.NotFound();
            var current = Sealed(db, Entries(db, id)).ToList();
            string sql = @base == "previous"
                ? "SELECT s.content, s.version, rl.name FROM seals s JOIN releases rl ON rl.id=s.release_id " +
                  // Nur Releases desselben Kunden, die vor diesem geplant sind (bei gleichem Datum das früher angelegte).
                  "WHERE rl.customer=$a AND s.release_id<>$b AND (rl.planned<$c OR (rl.planned=$c AND rl.id<$b)) " +
                  "ORDER BY rl.planned DESC, rl.id DESC, s.id DESC LIMIT 1"
                : "SELECT s.content, s.version, rl.name FROM seals s JOIN releases rl ON rl.id=s.release_id WHERE s.release_id=$b AND $a=$a AND $c=$c ORDER BY s.id DESC LIMIT 1";
            var b = db.Query(sql, x => (Content: x.GetString(0), Version: x.GetString(1), Name: x.GetString(2)), r.Customer, id, r.Planned).FirstOrDefault();
            if (b.Content is null)
                return Results.Ok(new { baseLabel = "", rows = ReleaseDiff.Compare([], current) });
            return Results.Ok(new { baseLabel = $"{b.Name} {b.Version}", rows = ReleaseDiff.Compare(Seal.Parse(b.Content).Entries, current) });
        });

        // Gelöschte Fassungen erscheinen als Platzhalter, damit die Lücke in der Kette erklärt ist.
        app.MapGet("/api/archive", (Db db) => db.Query("""
            SELECT s.id, s.release_id, r.name, r.customer, s.version, s.ts, s.approved_by, s.hash, '', '', '' FROM seals s JOIN releases r ON r.id=s.release_id
            UNION ALL
            SELECT seal_id, release_id, release_name, customer, version, ts, approved_by, hash, deleted_at, requested_by || ' / ' || deleted_by, reason FROM seal_tombstones
            ORDER BY 1 DESC
            """,
            x => new { id = x.GetInt64(0), releaseId = x.GetInt64(1), name = x.GetString(2), customer = x.GetString(3), version = x.GetString(4),
                ts = x.GetString(5), approvedBy = x.GetString(6), hash = x.GetString(7),
                deletedAt = x.GetString(8), deletedBy = x.GetString(9), deleteReason = x.GetString(10) }));

        // Rechnet den Prüfwert nach und prüft, ob die Fassung richtig in der Kette steht.
        app.MapGet("/api/archive/{id:long}/verify", (long id, Db db) =>
        {
            var rows = db.Query($"SELECT * FROM ({Seal.ChainSelect}) c WHERE id<=$a ORDER BY id DESC LIMIT 2",
                x => (Id: x.GetInt64(0), Content: x.IsDBNull(1) ? null : x.GetString(1), Hash: x.GetString(2), Prev: x.GetString(3)), id);
            if (rows.Count == 0 || rows[0].Id != id || rows[0].Content is null) return Results.NotFound();
            var s = rows[0];
            var expectedPrev = rows.Count > 1 ? rows[1].Hash : "";
            var ok = Seal.LinkOk(expectedPrev, s.Content, s.Hash, s.Prev);
            return Results.Ok(new { ok, hash = s.Hash });
        });

        // Versiegelte Fassung als PDF/A zum Ablegen und für Revisoren.
        // ?fassung=it|fach|mgmt liefert die Fassung für eine Zielgruppe, ohne Angabe die vollständige.
        app.MapGet("/api/archive/{id:long}/pdf", (long id, string? fassung, Db db) =>
        {
            var s = db.Query("SELECT content, hash, version FROM seals WHERE id=$a", x => (Content: x.GetString(0), Hash: x.GetString(1), Version: x.GetString(2)), id).FirstOrDefault();
            if (s.Content is null) return Results.NotFound();
            var sealedRel = Seal.Parse(s.Content);
            return PdfFile(sealedRel, s.Hash, s.Version, fassung, false, Customers.SealLogo(db, id), db.IsDemo);
        });

        // PDF eines Release, jederzeit: die zuletzt veröffentlichte Fassung, sonst ein Entwurf mit Wasserzeichen.
        app.MapGet("/api/releases/{id:long}/pdf", (long id, string? fassung, Db db) =>
        {
            var n = Notes(db, id);
            if (n is null) return Results.NotFound();
            return PdfFile(n.Value.Release, n.Value.Hash, n.Value.Release.Version, fassung, n.Value.Draft,
                n.Value.SealId is { } sid && !n.Value.Draft ? Customers.SealLogo(db, sid) : Customers.Logo(db, n.Value.Release.Customer), db.IsDemo);
        });

        // Daten für die Ansicht «Fertige Release Notes».
        app.MapGet("/api/releases/{id:long}/notes", (long id, Db db) =>
        {
            var n = Notes(db, id);
            if (n is null) return Results.NotFound();
            var (rel, hash, sealId, draft) = n.Value;
            // Mitversiegelte Applikationen, sonst (ältere Fassungen) die heute verknüpften.
            var apps = rel.Apps is { } sealedApps ? sealedApps.Select(a => new { name = a.Name, version = a.Version, owner = a.Owner, criticality = a.Criticality, newVersion = a.NewVersion ?? "" }).ToList()
                : db.Query("SELECT a.name, a.version, a.owner, a.criticality, ra.new_version FROM release_apps ra JOIN applications a ON a.id=ra.app_id WHERE ra.release_id=$a ORDER BY a.name",
                    x => new { name = x.GetString(0), version = x.GetString(1), owner = x.GetString(2), criticality = x.GetString(3), newVersion = x.GetString(4) }, id);
            return Results.Ok(new
            {
                draft, sealId, hash, release = rel, apps,
                risk = Risk.Max(rel.Entries.Select(e => e.Risk)),
                entries = rel.Entries.Select(e => new
                {
                    e.Category, e.Title, e.Reference, number = PdfArchive.Ref(e), e.Risk, e.Impact, e.Downtime, e.Rollback, e.SpecialTest, e.Original,
                    it = e.Description, techText = e.TextTech,
                    fach = PdfArchive.TextFor(e, "fach"), mgmt = PdfArchive.TextFor(e, "mgmt"),
                }),
            });
        });

        app.MapGet("/api/archive/{id:long}/html", (long id, Db db) =>
        {
            var s = db.Query("SELECT content, hash FROM seals WHERE id=$a", x => (Content: x.GetString(0), Hash: x.GetString(1)), id).FirstOrDefault();
            if (s.Content is null) return Results.NotFound();
            var r = Seal.Parse(s.Content);
            var h = new StringBuilder();
            static string E(string v) => v.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&#39;");
            h.Append($"<!doctype html><html lang=\"de\"><head><meta charset=\"utf-8\"><title>{E(r.Name)} {E(r.Version)}</title></head><body>");
            h.Append($"<h1>Release Notes {E(r.Name)} {E(r.Version)}</h1><p>Kunde: {E(r.Customer)} · Einführung: {E(r.Planned)}</p>");
            h.Append($"<p>{E(r.ByLine)} am {E(r.Ts)} · Autoren: {E(string.Join(", ", r.Authors))}</p>");
            if (r.Simple) h.Append("<p>Im einfachen Modus ohne Prüfung veröffentlicht.</p>");
            if (!string.IsNullOrEmpty(r.AuthorException)) h.Append($"<p><strong>Ausnahme vom Vier-Augen-Prinzip:</strong> {E(r.AuthorException)}</p>");
            foreach (var e in r.Entries)
                h.Append($"<h2>{E(e.Category)}: {E(e.Title)}</h2><p>{E(e.Description)}</p><p>Ticket: {E(e.Reference)} · Risiko: {E(e.Risk)} · Verantwortlich: {E(e.Owner)} · Betroffen: {E(e.Impact)}</p>");
            h.Append($"<hr><p>Prüfwert (SHA-256): {E(s.Hash)}</p></body></html>");
            return Results.File(Encoding.UTF8.GetBytes(h.ToString()), "text/html; charset=utf-8", $"ReleaseNotes-{id}.html");
        });
    }
    /// <summary>Einträge für eine Fassung, mit Originaltitel aus Heat, wo der Eintrag einen Kurznamen trägt.</summary>
    internal static SealedEntry[] Sealed(Db db, IEnumerable<Entry> entries)
    {
        var ch = HeatNames.Load(db, "changes");
        var inc = HeatNames.Load(db, "incidents");
        var prb = HeatNames.Load(db, "problems");
        return entries.Select(e => Seal.From(e) with { Original = HeatNames.OriginalFor(e, ch, inc, prb) }).ToArray();
    }

    /// <summary>Applikationen des Release mit Version, Verantwortlichen und Kritikalität. null, wenn keine verknüpft ist:
    /// dann bleibt die Fassung im bisherigen Format.</summary>
    internal static SealedApp[]? SealedApps(Db db, long id)
    {
        var apps = db.Query("""
            SELECT a.name, a.version, a.owner, a.criticality, ra.new_version FROM release_apps ra JOIN applications a ON a.id=ra.app_id
            WHERE ra.release_id=$a ORDER BY a.name COLLATE NOCASE
            """, x => new SealedApp(x.GetString(0), x.GetString(1), x.GetString(2), x.GetString(3), x.GetString(4).Trim() is { Length: > 0 } n ? n : null), id);
        return apps.Count > 0 ? apps.ToArray() : null;
    }

    /// <summary>Zuletzt versiegelte Fassung eines Release, sonst der aktuelle Stand als Entwurf.</summary>
    private static (SealedRelease Release, string Hash, long? SealId, bool Draft)? Notes(Db db, long id)
    {
        var r = Get(db, id);
        if (r is null) return null;
        var s = db.Query("SELECT id, content, hash FROM seals WHERE release_id=$a ORDER BY id DESC LIMIT 1",
            x => (Id: x.GetInt64(0), Content: x.GetString(1), Hash: x.GetString(2)), id).FirstOrDefault();
        if (s.Content is not null) return (Seal.Parse(s.Content), s.Hash, s.Id, false);
        var draft = new SealedRelease(id, r.Name, r.Customer, r.Version, r.Planned, "", Authors(db, id), AppClock.UtcNow.ToString("o"),
            Sealed(db, Entries(db, id)), null, Workflow.IsSimple(db) ? Workflow.SealMark : null, SealedApps(db, id));
        return (draft, "", null, true);
    }

    private static IResult PdfFile(SealedRelease r, string hash, string version, string? fassung, bool draft, byte[]? logo, bool demo)
    {
        var aud = PdfArchive.NormAudience(fassung);
        var suffix = (aud == "voll" ? "" : "-" + aud) + (draft ? "-Entwurf" : "") + (demo ? "-DEMO" : "");
        var name = string.Concat($"ReleaseNotes-{r.Name}-{version}{suffix}".Select(c => char.IsLetterOrDigit(c) || c is '-' or '.' ? c : '_'));
        return Results.File(PdfArchive.Render(r, hash, aud, draft, logo, demo), "application/pdf", name + ".pdf");
    }
}
