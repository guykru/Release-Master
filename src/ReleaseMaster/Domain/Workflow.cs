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

    public const string NeedsApproval = "Diese Fassung wurde im einfachen Modus ohne Prüfung veröffentlicht. Im vollen Ablauf braucht es zuerst eine Freigabe im Vier-Augen-Prinzip.";

    /// <summary>Im vollen Ablauf zählt eine Fassung aus dem einfachen Modus nicht als Freigabe: Sie hat weder Gates
    /// noch Vier-Augen-Prinzip durchlaufen. Go-Live und Verteilen verlangen dann eine echte Freigabe.</summary>
    public static bool OnlySimplySealed(Db db, long releaseId) =>
        !IsSimple(db) && db.Query("SELECT content FROM seals WHERE release_id=$a ORDER BY id DESC LIMIT 1", r => r.GetString(0), releaseId)
            .FirstOrDefault() is { } content && Seal.Parse(content).Simple;

    /// <summary>Was einen Eintrag im einfachen Modus vom Veröffentlichen abhält: nur Titel und Beschreibung sind Pflicht.</summary>
    public static string[] Gaps(Entry e)
    {
        var gaps = new List<string>();
        if (string.IsNullOrWhiteSpace(e.Title)) gaps.Add("Titel");
        if (string.IsNullOrWhiteSpace(e.Description)) gaps.Add("Beschreibung");
        return gaps.ToArray();
    }
}
