namespace ReleaseMaster.Domain;

/// <summary>Prüft ein Einführungsdatum gegen Freeze-Fenster, andere Releases, Termine und Wartungstage.</summary>
public static class Conflicts
{
    public sealed record Item(bool Ok, string Text);

    public static readonly string[] Weekdays = ["Mo", "Di", "Mi", "Do", "Fr", "Sa", "So"];

    public static string Short(DateOnly d) => Weekdays[((int)d.DayOfWeek + 6) % 7];

    public static List<Item> Check(DateOnly day, string customer, long releaseId,
        IReadOnlyList<(string Start, string End, string Name)> freezes,
        IReadOnlyList<(long Id, string Name, string Customer, string Planned)> releases,
        IReadOnlyList<(string Date, string Title)> events,
        IReadOnlyCollection<string> maintenanceDays)
    {
        var iso = day.ToString("yyyy-MM-dd");
        var list = new List<Item>();
        var freeze = freezes.FirstOrDefault(f => string.CompareOrdinal(f.Start, iso) <= 0 && string.CompareOrdinal(iso, f.End) <= 0);
        list.Add(freeze.Name is null ? new(true, "Ausserhalb aller Freeze-Fenster")
            : new(false, $"Liegt im Freeze «{freeze.Name}». Braucht eine Ausnahme-Freigabe."));

        var same = releases.Where(r => r.Id != releaseId && r.Planned == iso && string.Equals(r.Customer, customer, StringComparison.OrdinalIgnoreCase)).ToList();
        list.Add(same.Count == 0 ? new(true, "Kein anderes Release dieses Kunden am selben Tag")
            : new(false, "Gleicher Tag wie " + string.Join(", ", same.Select(r => "«" + r.Name + "»"))));

        foreach (var e in events.Where(e => e.Date == iso)) list.Add(new(false, $"Termin am selben Tag: «{e.Title}»"));

        if (maintenanceDays.Count > 0)
        {
            var wd = Short(day);
            list.Add(maintenanceDays.Contains(wd) ? new(true, $"Im Wartungsfenster ({wd})")
                : new(false, $"Kein Wartungstag ({wd}). Wartung ist am {string.Join(", ", maintenanceDays)}."));
        }
        return list;
    }
}
