using System.Text.RegularExpressions;
using ReleaseMaster.Api;

namespace ReleaseMaster.Domain;

/// <summary>Eine Zeile des Soll/Ist-Abgleichs. Result: ok, deviation, unplanned, missing, info.</summary>
public sealed record VerifyRow(string Kind, string Name, string Soll, string Ist, string Result, string Detail);

public sealed record VerifyServer(string Computer, string File, string Day, string Role);

public sealed record VerifyResult(long ReleaseId, string Release, string Customer, string Since, List<VerifyServer> Servers, List<VerifyRow> Rows,
    int Ok, int Deviations, int Unplanned, string Summary);

/// <summary>
/// Soll/Ist nach dem Go-Live: vergleicht das versiegelte Release mit dem Inventar der Server des Kunden. Soll sind die
/// Applikationen und Windows-Updates des Release (mit Zielversion, wenn ein Eintrag sie nennt), Ist das neueste Inventar
/// jedes Servers ab dem Einführungstag. Mit einem älteren Stand desselben Servers erkennt der Abgleich auch Änderungen,
/// die in keinem Release stehen.
/// </summary>
public static partial class Verify
{
    [GeneratedRegex(@"\bKB\d{6,8}\b", RegexOptions.IgnoreCase)]
    private static partial Regex Kb();

    [GeneratedRegex(@"(?:→|->|\bauf\b|\bto\b|\bversion\b|\bv)\s*(\d+(?:\.\d+)+[\w\-]*)", RegexOptions.IgnoreCase)]
    private static partial Regex Target();

    /// <summary>Zielversion aus dem Text eines Eintrags, z. B. «8.4.2 → 8.5.0» oder «auf Version 6.3.1». Die letzte Nennung gilt.</summary>
    public static string TargetVersion(string text)
    {
        var m = Target().Matches(text);
        return m.Count == 0 ? "" : m[^1].Groups[1].Value;
    }

    public static bool Mentions(string text, string name) =>
        name.Length >= 3 && Regex.IsMatch(text, @"(?<![\p{L}\p{N}])" + Regex.Escape(name) + @"(?![\p{L}\p{N}])", RegexOptions.IgnoreCase);

    private static string Count(IEnumerable<string> values) => string.Join(", ", values.GroupBy(v => v.Length > 0 ? v : "ohne Version")
        .OrderByDescending(g => g.Count()).Select(g => $"{g.Key} auf {g.Count()}"));

    public static VerifyResult Compute(Db db, long releaseId)
    {
        var r = ReleaseApi.Get(db, releaseId) ?? throw new InvalidOperationException("Release fehlt");
        var started = db.Query("SELECT live_started_at FROM releases WHERE id=$a", x => x.GetString(0), releaseId).FirstOrDefault() ?? "";
        var startedAt = Autopilot.ParseTime(started);
        var since = Autopilot.ParseDate(started) ?? (DateOnly.TryParseExact(r.Planned, "yyyy-MM-dd", out var p) ? p : DateOnly.FromDateTime(DateTime.Now));
        var entries = ReleaseApi.Entries(db, releaseId);
        var apps = Apps.All(db).Where(a => a.Customer.Equals(r.Customer, StringComparison.OrdinalIgnoreCase)).ToList();
        // Die beim Verknüpfen festgehaltene neue Version ist das Soll; ohne sie gilt die Version aus dem Text der Einträge.
        var planned = db.Query("SELECT app_id, new_version FROM release_apps WHERE release_id=$a", x => (Id: x.GetInt64(0), Version: x.GetString(1).Trim()), releaseId)
            .ToDictionary(x => x.Id, x => x.Version);
        var linked = planned.Keys.ToHashSet();

        // Soll: verknüpfte Applikationen und Applikationen, die ein Eintrag unter «Betroffene Systeme» oder im Titel nennt.
        var soll = new Dictionary<long, (AppRecord App, string Version, string Why)>();
        foreach (var a in apps)
        {
            var hits = entries.Where(e => Mentions(e.Impact + " " + e.Title, a.Name)).ToList();
            if (hits.Count == 0 && !linked.Contains(a.Id)) continue;
            var target = planned.GetValueOrDefault(a.Id, "") is { Length: > 0 } nv ? nv
                : hits.Select(e => TargetVersion(e.Title + " " + e.Description + " " + e.TextTech)).LastOrDefault(v => v.Length > 0) ?? "";
            soll[a.Id] = (a, target, hits.Count > 0 ? $"Eintrag «{hits[0].Title}»" : "im Release verknüpft");
        }
        var kbs = entries.SelectMany(e => Kb().Matches(e.Title + " " + e.Description + " " + e.TextTech).Select(m => m.Value.ToUpperInvariant())).Distinct().OrderBy(x => x).ToList();

        // Ist: neuestes Inventar jedes Servers ab dem Einführungstag, dazu der letzte Stand davor.
        var snaps = Autopilot.Snapshots(db, r.Customer);
        var servers = new List<VerifyServer>();
        var pairs = new List<(Autopilot.Snapshot After, Autopilot.Snapshot? Before)>();
        foreach (var g in snaps.GroupBy(s => s.Computer, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = g.OrderBy(Autopilot.DayOf).ThenBy(s => s.Id).ToList();
            // Mit gestartetem Go-Live zählt die Uhrzeit: ein Inventar vom Morgen vor dem Start ist «vorher».
            bool IsAfter(Autopilot.Snapshot s) => startedAt is { } t ? Autopilot.TimeOf(s) >= t : Autopilot.DayOf(s) >= since;
            ordered = ordered.OrderBy(Autopilot.TimeOf).ThenBy(s => s.Id).ToList();
            var after = ordered.LastOrDefault(IsAfter);
            if (after is null) continue;
            var before = ordered.LastOrDefault(s => !IsAfter(s));
            pairs.Add((after, before));
            servers.Add(new(after.Computer, after.File, Autopilot.DayOf(after).ToString("dd.MM.yyyy"), "nachher"));
            if (before is not null) servers.Add(new(before.Computer, before.File, Autopilot.DayOf(before).ToString("dd.MM.yyyy"), "vorher"));
        }

        var rows = new List<VerifyRow>();
        var now = pairs.Select(x => (x.After.Computer, V: Autopilot.VersionsOn(db, x.After.Inv, apps, r.Customer))).ToList();
        var then = pairs.Where(x => x.Before is not null).Select(x => (x.After.Computer, V: Autopilot.VersionsOn(db, x.Before!.Inv, apps, r.Customer)))
            .ToDictionary(x => x.Computer, x => x.V, StringComparer.OrdinalIgnoreCase);

        foreach (var (id, s) in soll.OrderBy(x => x.Value.App.Name, StringComparer.OrdinalIgnoreCase))
        {
            var found = now.Where(n => n.V.ContainsKey(id)).Select(n => (n.Computer, Ver: n.V[id])).ToList();
            var sollText = s.Version.Length > 0 ? s.Version : "Änderung laut Release";
            if (found.Count == 0) { rows.Add(new("app", s.App.Name, sollText, "auf keinem Server im Inventar", "info", s.Why)); continue; }
            var ist = Count(found.Select(f => f.Ver));
            if (s.Version.Length > 0)
            {
                // Gleichwertige Schreibweisen (8.5 und 8.5.0) sind keine Abweichung.
                var off = found.Where(f => !Rollouts.Same(f.Ver, s.Version) && Rollouts.Compare(f.Ver, s.Version) != 0).ToList();
                rows.Add(off.Count == 0
                    ? new("app", s.App.Name, sollText, ist, "ok", "wie geplant")
                    : new("app", s.App.Name, sollText, ist, "deviation", $"Abweichung auf {string.Join(", ", off.Select(f => f.Computer).Take(6))}"));
                continue;
            }
            var compared = found.Where(f => then.TryGetValue(f.Computer, out var t) && t.ContainsKey(id)).ToList();
            if (compared.Count == 0) { rows.Add(new("app", s.App.Name, sollText, ist, "info", "kein Stand vor dem Go-Live zum Vergleich")); continue; }
            var same = compared.Where(f => then[f.Computer][id] == f.Ver).ToList();
            rows.Add(same.Count == 0
                ? new("app", s.App.Name, sollText, ist, "ok", "Version hat sich geändert")
                : new("app", s.App.Name, sollText, ist, "deviation", $"unverändert auf {string.Join(", ", same.Select(f => f.Computer).Take(6))}"));
        }

        var total = pairs.Count;
        foreach (var kb in kbs)
        {
            var on = pairs.Where(x => x.After.Inv.Kbs.Any(k => k.Id.Equals(kb, StringComparison.OrdinalIgnoreCase))).Select(x => x.After.Computer).ToList();
            if (total == 0) { rows.Add(new("kb", kb, "installiert", "kein Inventar", "info", "")); continue; }
            rows.Add(on.Count == total ? new("kb", kb, "installiert", $"auf {on.Count} von {total} Servern", "ok", "wie geplant")
                : on.Count == 0 ? new("kb", kb, "installiert", $"auf 0 von {total} Servern", "missing", "auf keinem Server gefunden")
                : new("kb", kb, "installiert", $"auf {on.Count} von {total} Servern", "deviation",
                    "fehlt auf " + string.Join(", ", pairs.Select(x => x.After.Computer).Except(on, StringComparer.OrdinalIgnoreCase).Take(6))));
        }

        // Ungeplant: Versionen, die sich ohne Release geändert haben, und neue Updates, die kein Eintrag nennt.
        foreach (var (computer, v) in now)
        {
            if (!then.TryGetValue(computer, out var old)) continue;
            foreach (var (id, ver) in v)
            {
                if (soll.ContainsKey(id) || !old.TryGetValue(id, out var was) || was == ver) continue;
                var app = apps.First(a => a.Id == id);
                rows.Add(new("app", $"{app.Name} / {computer}", "nicht im Release", $"{was} → {ver}", "unplanned", "Ungeplante Änderung"));
            }
        }
        var extraKbs = pairs.Where(x => x.Before is not null)
            .SelectMany(x => x.After.Inv.Kbs.Select(k => k.Id.ToUpperInvariant()).Except(x.Before!.Inv.Kbs.Select(k => k.Id.ToUpperInvariant())).Select(k => (k, x.After.Computer)))
            .Where(x => !kbs.Contains(x.k)).GroupBy(x => x.k).ToList();
        if (extraKbs.Count > 0)
            rows.Add(new("kb", string.Join(", ", extraKbs.Select(g => g.Key).Take(8)) + (extraKbs.Count > 8 ? " …" : ""), "nicht im Release",
                $"neu auf {extraKbs.SelectMany(g => g.Select(x => x.Computer)).Distinct(StringComparer.OrdinalIgnoreCase).Count()} Servern", "unplanned", "Ungeplante Updates"));

        int ok = rows.Count(x => x.Result == "ok"), dev = rows.Count(x => x.Result is "deviation" or "missing"), un = rows.Count(x => x.Result == "unplanned");
        var summary = total == 0
            ? $"Noch kein Inventar ab dem {since:dd.MM.yyyy}. Inventar der Server nach dem Go-Live einlesen."
            : $"{ok} von {rows.Count(x => x.Result != "info" && x.Result != "unplanned")} wie geplant" + (dev > 0 ? $", {dev} Abweichungen" : "") + (un > 0 ? $", {un} ungeplante Änderungen" : "") + $" · {total} Server";
        return new(releaseId, r.Name, r.Customer, since.ToString("yyyy-MM-dd"), servers, rows, ok, dev, un, summary);
    }
}
