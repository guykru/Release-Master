using ReleaseMaster.Api;

namespace ReleaseMaster.Domain;

/// <summary>Vorschlag für eine Applikation eines Release: bisherige Version, neue Version (falls bekannt) und ob sie schon gilt.</summary>
public sealed record VersionProposal(long AppId, string Name, string Customer, string From, string To, bool Known, bool Current);

/// <summary>
/// Nach dem Go-Live und der Nachbetrachtung (erfolgreich oder mit Problemen) werden die neuen Versionen der Applikationen des
/// Release in die Applikationsliste übernommen. Die neue Version kommt aus der eingeplanten Zielversion (Autopilot, Rollout);
/// für andere verknüpfte Applikationen kann die Person sie eintragen. Jede übernommene Version merkt sich das Release
/// («Zuletzt aktualisiert in»). Bei «Zurückgerollt» gibt es keine Übernahme.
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
            SELECT a.id, a.name, a.customer, a.version FROM release_apps ra JOIN applications a ON a.id=ra.app_id
            WHERE ra.release_id=$a ORDER BY a.name, a.customer
            """, r => (Id: r.GetInt64(0), Name: r.GetString(1), Customer: r.GetString(2), Version: r.GetString(3)), releaseId)
            .Select(a =>
            {
                var to = planned.GetValueOrDefault(a.Id, "");
                return new VersionProposal(a.Id, a.Name, a.Customer, a.Version, to, to.Length > 0, to.Length > 0 && Rollouts.UpToDate(a.Version, to));
            }).ToList();
    }

    /// <summary>
    /// Übernimmt die angegebenen Versionen und hält fest, dass die Übernahme für dieses Release erledigt ist (auch wenn keine
    /// Version übernommen wurde). Gibt die Änderungen als Text zurück oder eine Fehlermeldung.
    /// </summary>
    public static (List<string> Changed, string? Error) Apply(Db.Tx tx, long releaseId, string releaseName, IReadOnlyList<(long AppId, string Version)> items, string user, bool auto)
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
        tx.Exec("UPDATE releases SET versions_at=$a, versions_by=$b WHERE id=$c", DateTime.UtcNow.ToString("o"), user, releaseId);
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
}
