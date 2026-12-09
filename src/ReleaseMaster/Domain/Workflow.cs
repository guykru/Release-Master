namespace ReleaseMaster.Domain;

/// <summary>
/// Arbeitsweise der ganzen Installation. «Voll»: Gates, Vier-Augen-Freigabe, Go/No-Go, Go-Live, Nachbetrachtung.
/// «Einfach»: Einträge erfassen und ohne Prüfung als versiegeltes PDF veröffentlichen. Umschalten löscht nichts.
/// Einschalten des einfachen Modus lockert die Kontrollen und braucht darum, wie bei der Freigaberegel,
/// die Bestätigung einer zweiten administrierenden Person, falls es eine gibt. Zurück zum vollen Ablauf gilt sofort.
/// </summary>
public static class Workflow
{
    public const string Full = "Voll";
    public const string Simple = "Einfach";
    public static readonly string[] All = [Full, Simple];

    public const string Key = "Workflow:Mode";
    public const string PendingKey = "Workflow:Mode:Pending";
    public const string PendingByKey = "Workflow:Mode:PendingBy";

    /// <summary>Vermerk in Siegel, PDF und Audit für Fassungen aus dem einfachen Modus.</summary>
    public const string SealMark = "einfacher Modus";

    /// <summary>Phasen im einfachen Modus.</summary>
    public const string Draft = "Entwurf", Published = "Veröffentlicht";
    public static readonly string[] Stages = [Draft, Published];

    public static string Current(Db db) => AuthorRule.Get(db, Key) is { } v && All.Contains(v) ? v : Full;

    public static bool IsSimple(Db db) => Current(db) == Simple;

    /// <summary>Was einen Eintrag im einfachen Modus vom Veröffentlichen abhält: nur Titel und Beschreibung sind Pflicht.</summary>
    public static string[] Gaps(Entry e)
    {
        var gaps = new List<string>();
        if (string.IsNullOrWhiteSpace(e.Title)) gaps.Add("Titel");
        if (string.IsNullOrWhiteSpace(e.Description)) gaps.Add("Beschreibung");
        return gaps.ToArray();
    }
}
