using ReleaseMaster.Api;

namespace ReleaseMaster.Domain;

/// <summary>Vorschlag für eine Applikation eines Release: bisherige Version, neue Version (falls bekannt) und ob sie schon gilt.</summary>
/// <c>Explicit</c>: beim Verknüpfen festgehalten (mitversiegelt), sonst aus der eingeplanten Zielversion.
public sealed record VersionProposal(long AppId, string Name, string Customer, string From, string To, bool Known, bool Current, bool Explicit = false);

/// <summary>
/// Nach dem Go-Live und der Nachbetrachtung (erfolgreich oder mit Problemen) werden die neuen Versionen der Applikationen des
/// Release in die Applikationsliste übernommen. Die neue Version kommt aus der eingeplanten Zielversion (Autopilot, Rollout);
/// für andere verknüpfte Applikationen kann die Person sie eintragen. Jede übernommene Version merkt sich das Release
/// («Zuletzt aktualisiert in»). Bei «Zurückgerollt» gibt es keine Übernahme.
/// Seit Schema 18 wird die neue Version schon beim Verknüpfen festgehalten (release_apps.new_version). Solche Versionen
/// schreibt die Nachbetrachtung ohne Rückfrage zurück. Ein späterer Rollback setzt sie anhand des Versionsverlaufs zurück.
/// </summary>
public static class VersionTakeover
{
    public const string AutoSetting = "Apps:VersionsAuto";
    public const int MaxVersion = 200;

    /// <summary>Ergebnisse der Nachbetrachtung, nach denen die Versionen gelten.</summary>
    public static bool ResultAllows(string result) => result == GoLiveApi.Results3[0] || result == GoLiveApi.Results3[1];

    public static List<VersionProposal> Proposals(Db.Tx tx, long releaseId)
    {
        var plannedAll = tx.Read("SELECT app_id, version FROM app_rollouts WHERE release_id=$a AND state=$b",
            r => (AppId: r.GetInt64(0), Version: r.GetString(1).Trim()), releaseId, Rollouts.Planned);
        var planned = plannedAll.GroupBy(x => x.AppId)
            // Mehrere eingeplante Versionen für dieselbe Applikation: die höchste gilt.
            .ToDictionary(g => g.Key, g => g.Select(x => x.Version).Aggregate((a, b) => Rollouts.Compare(a, b) >= 0 ? a : b));
        return tx.Read("""
            SELECT a.id, a.name, a.customer, a.version, ra.new_version FROM release_apps ra JOIN applications a ON a.id=ra.app_id
            WHERE ra.release_id=$a ORDER BY a.name, a.customer
            """, r => (Id: r.GetInt64(0), Name: r.GetString(1), Customer: r.GetString(2), Version: r.GetString(3), New: r.GetString(4).Trim()), releaseId)
            .Select(a =>
            {
                var to = a.New.Length > 0 ? a.New : planned.GetValueOrDefault(a.Id, "");
                // Von Rollout oder Autopilot eingetragen (gleich einer eingeplanten Zielversion): bleibt eine Zielversion, die nur mit
                // der Einstellung «automatisch» ohne Rückfrage zurückgeschrieben wird. Sonst von einer Person festgehalten.
                var isExplicit = a.New.Length > 0 && !plannedAll.Any(x => x.AppId == a.Id && Rollouts.Same(x.Version, a.New));
                // Festgehaltene Version: gilt erst, wenn sie genau so in der Liste steht (eine Rückstufung ist auch eine Änderung).
                var current = to.Length > 0 && (isExplicit ? Rollouts.Same(a.Version, to) : Rollouts.UpToDate(a.Version, to));
                return new VersionProposal(a.Id, a.Name, a.Customer, a.Version, to, to.Length > 0, current, isExplicit);
            }).ToList();
    }

    /// <summary>
    /// Rollout oder Autopilot plant <paramref name="version"/> in ein Release ein: sie wird die neue Version der Applikation, wenn noch
    /// keine festgehalten ist oder die festgehaltene selbst eine (tiefere) eingeplante Zielversion ist. Von Hand festgehaltene bleiben.
    /// </summary>
    public static void PlanNewVersion(Db.Tx tx, long releaseId, long appId, string version)
    {
        var v = version.Trim();
        if (tx.Scalar("SELECT new_version FROM release_apps WHERE release_id=$a AND app_id=$b", releaseId, appId) is not string nv) return;
        nv = nv.Trim();
        var fromPlan = nv.Length > 0 && tx.Read("SELECT version FROM app_rollouts WHERE release_id=$a AND app_id=$b AND state=$c",
            r => r.GetString(0), releaseId, appId, Rollouts.Planned).Any(x => Rollouts.Same(x, nv));
        if (nv.Length == 0 || fromPlan && Rollouts.Compare(v, nv) > 0)
            tx.Exec("UPDATE release_apps SET new_version=$a WHERE release_id=$b AND app_id=$c", v, releaseId, appId);
    }

    /// <summary>
    /// Eine eingeplante Zielversion wird zurückgesetzt, ausgelassen oder verschoben: stammt die neue Version im Release aus dieser
    /// Einplanung, wird sie wieder leer (sonst schriebe die Nachbetrachtung sie trotzdem zurück). Ändert das eine freigegebene
    /// Fassung, öffnet es das Release wieder. Archivierte Releases bleiben unverändert.
    /// </summary>
    public static void UnplanNewVersion(Db.Tx tx, long appId, string version, string user)
    {
        var rel = tx.Read("SELECT release_id FROM app_rollouts WHERE app_id=$a AND version=$b AND state=$c",
            r => r.GetInt64(0), appId, version.Trim(), Rollouts.Planned).FirstOrDefault();
        // Archivierte Releases und solche mit offenem Löschantrag bleiben, wie sie sind (wie Rollouts.NextRelease).
        if (rel == 0 || tx.Scalar("SELECT 1 FROM releases WHERE id=$a AND archived_at='' AND delete_requested_by=''", rel) is null) return;
        if (tx.Scalar("SELECT new_version FROM release_apps WHERE release_id=$a AND app_id=$b", rel, appId) is not string nv || !Rollouts.Same(nv, version)) return;
        tx.Exec("UPDATE release_apps SET new_version='' WHERE release_id=$a AND app_id=$b", rel, appId);
        EntryApi.Reopen(tx, rel, user);
        EntryApi.ReleaseAuthor(tx, rel, user);
    }

    /// <summary>
    /// Übernimmt die angegebenen Versionen und hält fest, dass die Übernahme für dieses Release erledigt ist (auch wenn keine
    /// Version übernommen wurde). Gibt die Änderungen als Text zurück oder eine Fehlermeldung.
    /// </summary>
    public static (List<string> Changed, string? Error) Apply(Db.Tx tx, long releaseId, string releaseName, IReadOnlyList<(long AppId, string Version)> items, string user, bool auto, bool close = true)
    {
        var props = Proposals(tx, releaseId).ToDictionary(p => p.AppId);
        var changed = new List<string>();
        var seen = new HashSet<long>();
        foreach (var (appId, raw) in items)
        {
            var v = (raw ?? "").Trim();
            if (!props.TryGetValue(appId, out var p)) return ([], "Diese Applikation gehört nicht zum Release.");
            if (!seen.Add(appId)) return ([], $"{p.Name} ist doppelt angegeben.");
            if (v.Length == 0 || v.Length > MaxVersion) return ([], $"Version von {p.Name} ist leer oder länger als {MaxVersion} Zeichen.");
            if (Rollouts.Same(p.From, v)) continue;
            Apps.SetFromRelease(tx, appId, v, releaseId, releaseName, user);
            changed.Add($"{p.Name}{(p.Customer.Length > 0 ? " (" + p.Customer + ")" : "")}: {(p.From.Length > 0 ? p.From : "leer")} → {v}");
            // Wie beim Inventar: Ist die Version neuer als bei allen anderen Kunden, wird sie Zielversion.
            if (p.Customer.Trim().Length > 0) Rollouts.NoteVersion(tx, p.Name, v, $"{Apps.FromRelease(releaseName)}, Kunde {p.Customer.Trim()}", user);
        }
        if (close) tx.Exec("UPDATE releases SET versions_at=$a, versions_by=$b WHERE id=$c", AppClock.UtcNow.ToString("o"), user, releaseId);
        tx.Audit(user, auto ? "Versionen automatisch übernommen" : "Versionen übernommen",
            $"Release #{releaseId} {releaseName}: " + (changed.Count > 0 ? string.Join("; ", changed) : "keine Version geändert"));
        return (changed, null);
    }

    /// <summary>Ob die Einführung über «Zurückgerollt» abgebrochen wurde (dann gilt keine neue Version).</summary>
    public static bool LiveRolledBack(Db.Tx tx, long releaseId) =>
        (tx.Scalar("SELECT live_state FROM releases WHERE id=$a", releaseId) as string) == LiveApi.RolledBack;

    /// <summary>Applikationen, deren Version noch aus diesem Release stammt (Name und Kunde).</summary>
    public static List<string> StillFromRelease(Db.Tx tx, long releaseId) =>
        tx.Read("SELECT name, customer FROM applications WHERE version_release_id=$a ORDER BY name, customer",
            r => r.GetString(0) + (r.GetString(1).Trim().Length > 0 ? " (" + r.GetString(1).Trim() + ")" : ""), releaseId);

    /// <summary>Alle bekannten, noch nicht geltenden Versionen (für die automatische Übernahme).</summary>
    public static List<(long AppId, string Version)> KnownOpen(Db.Tx tx, long releaseId) =>
        Proposals(tx, releaseId).Where(p => p.Known && !p.Current).Select(p => (p.AppId, p.To)).ToList();

    /// <summary>
    /// Nach der Nachbetrachtung: festgehaltene Versionen immer, eingeplante Zielversionen nur mit der Einstellung «automatisch».
    /// Abgeschlossen ist die Übernahme erst, wenn keine Applikation ohne bekannte Version übrig bleibt; sonst fragt das Cockpit
    /// nach dem Rest.
    /// </summary>
    public static void AfterReview(Db.Tx tx, long releaseId, string releaseName, string user, bool auto)
    {
        var props = Proposals(tx, releaseId);
        var items = props.Where(p => p.Known && !p.Current && (p.Explicit || auto)
                // Ohne Rückfrage nie zurückstufen: ist die Liste inzwischen neuer (z. B. Inventar), entscheidet eine Person im Cockpit.
                && !(p.From.Trim().Length > 0 && Rollouts.Compare(p.From, p.To) > 0)
                // Schon einmal aus diesem Release zurückgeschrieben und seither von Hand geändert: die Korrektur bleibt
                // (erneutes Speichern der Nachbetrachtung überschreibt sie nicht).
                && !WrittenBack(tx, p.AppId, releaseId, p.To))
            .Select(p => (p.AppId, p.To)).ToList();
        if (items.Count == 0)
        {
            // Alles gilt schon: die Übernahme ist erledigt, das Cockpit fragt nicht weiter.
            if (props.Count > 0 && props.All(p => p.Current))
                tx.Exec("UPDATE releases SET versions_at=$a, versions_by=$b WHERE id=$c", AppClock.UtcNow.ToString("o"), user, releaseId);
            return;
        }
        var close = props.All(p => p.Current || items.Any(i => i.AppId == p.AppId));
        Apply(tx, releaseId, releaseName, items, user, auto: true, close);
    }

    /// <summary>Ob der letzte Verlaufseintrag dieses Release für die Applikation genau diese Version geschrieben hat.</summary>
    private static bool WrittenBack(Db.Tx tx, long appId, long releaseId, string version) =>
        tx.Read("SELECT to_version FROM app_versions WHERE app_id=$a AND release_id=$b ORDER BY id DESC LIMIT 1",
            r => r.GetString(0), appId, releaseId).FirstOrDefault() is { } last && Rollouts.Same(last, version);

    /// <summary>
    /// Rollback: setzt jede Version, die noch aus diesem Release stammt, auf den Stand davor zurück (aus dem Versionsverlauf,
    /// mit der vorherigen Herkunft). Wer die Version seither geändert hat, behält seine Änderung. Gibt die zurückgesetzten
    /// Applikationen zurück und die, für die kein Verlauf vorliegt (Übernahme vor Schema 18).
    /// </summary>
    public static (List<string> Reset, List<string> Unknown) Reset(Db.Tx tx, long releaseId, string releaseName, string why, string user)
    {
        var apps = tx.Read("SELECT id, name, customer, version FROM applications WHERE version_release_id=$a ORDER BY name, customer",
            r => (Id: r.GetInt64(0), Name: r.GetString(1), Label: r.GetString(1) + (r.GetString(2).Trim().Length > 0 ? " (" + r.GetString(2).Trim() + ")" : ""), Version: r.GetString(3)), releaseId);
        var reset = new List<string>(); var unknown = new List<string>();
        foreach (var a in apps)
        {
            var rows = tx.Read("""
                SELECT from_version, to_version, prev_from, prev_at, prev_release_id FROM app_versions
                WHERE app_id=$a AND release_id=$b ORDER BY id DESC
                """, r => (From: r.GetString(0), To: r.GetString(1), Prev: new Apps.Origin(r.GetString(2), r.GetString(3), r.GetInt64(4))), a.Id, releaseId);
            if (rows.Count == 0 || !Rollouts.Same(rows[0].To, a.Version)) { unknown.Add(a.Label); continue; }
            // Hat dasselbe Release die Version mehrmals geschrieben (z. B. 1 → 2, später 2 → 3), zurück bis vor seine erste Änderung.
            var h = rows[0];
            for (var i = 1; i < rows.Count && h.Prev.ReleaseId == releaseId; i++)
                if (Rollouts.Same(rows[i].To, h.From)) h = rows[i];
            var cur = Apps.Current(tx, a.Id)!.Value;
            tx.Exec("UPDATE applications SET version=$a, version_from=$b, version_at=$c, version_release_id=$d, updated_at=$e, updated_by=$f WHERE id=$g",
                h.From, h.Prev.From, h.Prev.At, h.Prev.ReleaseId, AppClock.UtcNow.ToString("o"), user, a.Id);
            Apps.LogVersion(tx, a.Id, releaseId, a.Version, h.From, $"Zurückgesetzt: {Apps.FromRelease(releaseName)} {why}", user, cur.Origin);
            reset.Add($"{a.Label}: {a.Version} → {(h.From.Length > 0 ? h.From : "leer")}");
            DropTargetFrom(tx, a.Name, a.Version, releaseName, user);
        }
        // Nach einem Rollback ist nichts mehr übernommen: kommt das Release später doch, fragt das Cockpit erneut.
        if (reset.Count > 0) tx.Exec("UPDATE releases SET versions_at='', versions_by='' WHERE id=$a", releaseId);
        if (reset.Count > 0)
            tx.Audit(user, "Versionen zurückgesetzt", $"Release #{releaseId} {releaseName} {why}: " + string.Join("; ", reset));
        if (unknown.Count > 0)
            tx.Audit(user, "Versionen nicht zurückgesetzt", $"Release #{releaseId} {releaseName} {why}: kein passender Versionsverlauf, bitte in der Applikationsliste prüfen: " + string.Join(", ", unknown));
        return (reset, unknown);
    }

    /// <summary>
    /// Hat die zurückgesetzte Version beim Übernehmen die Zielversion gesetzt (Quelle dieses Release) und hat sie kein aktiver Kunde
    /// mehr, gilt sie nicht mehr als Ziel: sonst schlügen Autopilot und Rollout allen Kunden die zurückgerollte Version vor.
    /// </summary>
    private static void DropTargetFrom(Db.Tx tx, string name, string version, string releaseName, string user)
    {
        var t = Rollouts.TargetOf(tx, name);
        if (t is null || !Rollouts.Same(t.Version, version) || !t.Source.StartsWith(Apps.FromRelease(releaseName), StringComparison.Ordinal)) return;
        if (tx.Read("SELECT version FROM applications WHERE name=$a AND status='Aktiv'", r => r.GetString(0), name.Trim()).Any(v => Rollouts.Same(v, version))) return;
        tx.Exec("DELETE FROM app_targets WHERE name=$a", t.Name);
        tx.Audit(user, "Zielversion entfernt", $"{t.Name}: {t.Version} stammte aus {Apps.FromRelease(releaseName)}, das zurückgerollt wurde. Zielversion bitte neu setzen.");
    }
}
