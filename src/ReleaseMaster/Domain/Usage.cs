namespace ReleaseMaster.Domain;

/// <summary>
/// Welche Funktionen in den letzten Tagen genutzt wurden, gezählt aus dem Audit-Trail. Grundlage für die Frage, was man
/// ausblenden oder in den einfachen Modus verschieben kann. Liest nur, speichert nichts Neues.
/// </summary>
public static class Usage
{
    /// <summary>Funktion, ihre Audit-Aktionen (Anfang des Aktionsnamens) und wo sie in der App liegt.</summary>
    public sealed record Feature(string Name, string Where, string[] Actions);

    public static readonly Feature[] Features =
    [
        new("Einträge erfassen und bearbeiten", "Release › Board", ["Eintrag hinzugefügt", "Eintrag geändert", "Eintrag verschoben", "Eintrag entfernt"]),
        new("Kommentare", "Eintrag › Kommentare", ["Kommentar"]),
        new("Testnachweis-Dokumente", "Eintrag › Testnachweis", ["Testnachweis hochgeladen", "Testnachweis heruntergeladen", "Testnachweis entfernt"]),
        new("Autopilot", "Release › Cockpit", ["Autopilot", "Vorschlag des Autopiloten", "Release vom Rhythmus angelegt"]),
        new("Assistent und KI", "Eintrag, Cockpit", ["Assistent genutzt", "Eigenen KI-Schlüssel"]),
        new("Go / No-Go", "Release › Cockpit", ["Release freigegeben und versiegelt", "No-Go", "Go mit Ausnahmen", "Vier-Augen-Ausnahme"]),
        new("Verteilen und Kenntnisnahme", "Release › Verteilen", ["Empfänger", "Kenntnisnahme bestätigt", "Release-Info geöffnet", "Frage gestellt"]),
        new("Go-Live-Tag und Hypercare", "Release › Go-Live", ["Go-Live", "Hypercare", "Rollback ausgelöst"]),
        new("Nachbetrachtung", "Release › Cockpit", ["Nachbetrachtung"]),
        new("Soll/Ist mit Inventar", "Release › Soll/Ist", ["Soll/Ist als Nachweis versiegelt", "Inventar"]),
        new("Einfacher Modus: veröffentlichen", "Release › Cockpit", ["Release veröffentlicht (einfacher Modus)"]),
        new("Archiv", "Releases › Archiv", ["Release archiviert", "Löschantrag"]),
        new("Kalender, Freeze-Fenster und Termine", "Kalender", ["Freeze-Fenster", "Termin", "Einführung verschoben"]),
        new("Applikationsliste", "Bibliothek › Applikationen", ["Applikation erfasst", "Applikation geändert", "Applikation gelöscht", "Applikationen gelöscht", "Applikationen importiert", "Applikationen verknüpft", "Neue Version festgehalten", "Versionen"]),
        new("Export der Applikationsliste", "Bibliothek › Applikationen", ["Applikationsliste exportiert"]),
        new("Versionen verteilen (mehrere Kunden)", "Bibliothek › Applikationen", ["Verteilung", "Zielversion"]),
        new("Eigene Listen und Formulare", "Bibliothek › Listen", ["Liste"]),
        new("Kundenkartei", "Bibliothek › Kunden", ["Kunde", "Kunden importiert", "Kundenkartei", "Kontakt"]),
        new("Ticket-System", "Bibliothek › Tickets", ["Ticket-", "Kurzname gesetzt", "Applikationen aus Tickets bestätigt"]),
        new("Prüfer-Links für externe Prüfer", "Release › Prüfer-Modus", ["Prüfer-Link", "Prüfer-Zugriff"]),
        new("Sicherung", "Einstellungen › Datenbank und Sicherung", ["Sicherung"]),
    ];

    public sealed record Row(string Name, string Where, int Count, int People, string LastUsed);

    /// <summary>Nutzung je Funktion in den letzten <paramref name="days"/> Tagen, meistgenutzte zuerst, nie genutzte am Schluss.</summary>
    public static List<Row> For(Db db, int days)
    {
        var since = AppClock.UtcNow.AddDays(-days).ToString("o");
        var rows = db.Query("SELECT action, user, ts FROM audit WHERE ts >= $a", x => (Action: x.GetString(0), User: x.GetString(1), Ts: x.GetString(2)), since);
        return Features.Select(f =>
        {
            var hits = rows.Where(r => f.Actions.Any(a => r.Action.StartsWith(a, StringComparison.Ordinal))).ToList();
            return new Row(f.Name, f.Where, hits.Count, hits.Select(h => h.User).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                hits.Count == 0 ? "" : hits.Max(h => h.Ts)!);
        }).OrderByDescending(r => r.Count).ThenBy(r => r.Name, StringComparer.Ordinal).ToList();
    }
}
