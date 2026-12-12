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
        var planned = tx.Read("SELECT app_id, version FROM app_rollouts WHERE release_id=$a AND state=$b",
            r => (AppId: r.GetInt64(0), Version: r.GetString(1)), releaseId, Rollouts.Planned)
            .GroupBy(x => x.AppId)
            // Mehrere eingeplante Versionen für dieselbe Applikation: die höchste gilt.
            .ToDictionary(g => g.Key, g => g.Select(x => x.Version.Trim()).Aggregate((a, b) => Rollouts.Compare(a, b) >= 0 ? a : b));
        return tx.Read("""
            SELECT a.id, a.name, a.customer, a.version, ra.new_version FROM release_apps ra JOIN applications a ON a.id=ra.app_id
            WHERE ra.release_id=$a ORDER BY a.name, a.customer
            """, r => (Id: r.GetInt64(0), Name: r.GetString(1), Customer: r.GetString(2), Version: r.GetString(3), New: r.GetString(4).Trim()), releaseId)
            .Select(a =>
            {
                var to = a.New.Length > 0 ? a.New : planned.GetValueOrDefault(a.Id, "");
                // Festgehaltene Version: gilt erst, wenn sie genau so in der Liste steht (eine Rückstufung ist auch eine Änderung).
                var current = to.Length > 0 && (a.New.Length > 0 ? Rollouts.Same(a.Version, to) : Rollouts.UpToDate(a.Version, to));
                return new VersionProposal(a.Id, a.Name, a.Customer, a.Version, to, to.Length > 0, current, a.New.Length > 0);
            }).ToList();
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
        if (close) tx.Exec("UPDATE releases SET versions_at=$a, versions_by=$b WHERE id=$c", DateTime.UtcNow.ToString("o"), user, releaseId);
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
        var items = props.Where(p => p.Known && !p.Current && (p.Explicit || auto)).Select(p => (p.AppId, p.To)).ToList();
        if (items.Count == 0) return;
        var close = props.All(p => p.Current || items.Any(i => i.AppId == p.AppId));
        Apply(tx, releaseId, releaseName, items, user, auto: true, close);
    }

    /// <summary>
    /// Rollback: setzt jede Version, die noch aus diesem Release stammt, auf den Stand davor zurück (aus dem Versionsverlauf,
    /// mit der vorherigen Herkunft). Wer die Version seither geändert hat, behält seine Änderung. Gibt die zurückgesetzten
    /// Applikationen zurück und die, für die kein Verlauf vorliegt (Übernahme vor Schema 18).
    /// </summary>
    public static (List<string> Reset, List<string> Unknown) Reset(Db.Tx tx, long releaseId, string releaseName, string why, string user)
    {
        var apps = tx.Read("SELECT id, name, customer, version FROM applications WHERE version_release_id=$a ORDER BY name, customer",
            r => (Id: r.GetInt64(0), Label: r.GetString(1) + (r.GetString(2).Trim().Length > 0 ? " (" + r.GetString(2).Trim() + ")" : ""), Version: r.GetString(3)), releaseId);
        var reset = new List<string>(); var unknown = new List<string>();
        foreach (var a in apps)
        {
            var h = tx.Read("""
                SELECT from_version, to_version, prev_from, prev_at, prev_release_id FROM app_versions
                WHERE app_id=$a AND release_id=$b ORDER BY id DESC LIMIT 1
                """, r => (From: r.GetString(0), To: r.GetString(1), Prev: new Apps.Origin(r.GetString(2), r.GetString(3), r.GetInt64(4))), a.Id, releaseId).FirstOrDefault();
            if (h.To is null || !Rollouts.Same(h.To, a.Version)) { unknown.Add(a.Label); continue; }
            var cur = Apps.Current(tx, a.Id)!.Value;
            tx.Exec("UPDATE applications SET version=$a, version_from=$b, version_at=$c, version_release_id=$d, updated_at=$e, updated_by=$f WHERE id=$g",
                h.From, h.Prev.From, h.Prev.At, h.Prev.ReleaseId, DateTime.UtcNow.ToString("o"), user, a.Id);
            Apps.LogVersion(tx, a.Id, releaseId, a.Version, h.From, $"Zurückgesetzt: {Apps.FromRelease(releaseName)} {why}", user, cur.Origin);
            reset.Add($"{a.Label}: {a.Version} → {(h.From.Length > 0 ? h.From : "leer")}");
        }
        // Nach einem Rollback ist nichts mehr übernommen: kommt das Release später doch, fragt das Cockpit erneut.
        if (reset.Count > 0) tx.Exec("UPDATE releases SET versions_at='', versions_by='' WHERE id=$a", releaseId);
        if (reset.Count > 0)
            tx.Audit(user, "Versionen zurückgesetzt", $"Release #{releaseId} {releaseName} {why}: " + string.Join("; ", reset));
        return (reset, unknown);
    }
}
