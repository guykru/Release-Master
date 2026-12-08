namespace ReleaseMaster.Domain;

/// <summary>
/// Regel «Wer mitgeschrieben hat, darf nicht freigeben». Nur Administratoren ändern sie.
/// Lockern braucht die Bestätigung einer zweiten administrierenden Person, falls es eine gibt; verschärfen gilt sofort.
/// </summary>
public static class AuthorRule
{
    public const string Strict = "Streng";
    public const string Reason = "Mit Begründung";
    public const string Off = "Aus";
    public static readonly string[] All = [Strict, Reason, Off];

    public const string Key = "Approval:AuthorRule";
    public const string PendingKey = "Approval:AuthorRule:Pending";
    public const string PendingByKey = "Approval:AuthorRule:PendingBy";
    public const int MinReason = 10;

    /// <summary>Je höher, desto strenger.</summary>
    public static int Level(string rule) => rule switch { Strict => 2, Reason => 1, _ => 0 };

    public static string Current(Db db) => Get(db, Key) is { } v && All.Contains(v) ? v : Strict;

    public static string? Get(Db db, string key) =>
        db.Query("SELECT value FROM settings WHERE key=$a", r => r.GetString(0), key).FirstOrDefault();

    /// <summary>
    /// Prüft, ob ein Mitautor freigeben darf. Gibt den Fehlertext zurück (oder null) und den Vermerk für Siegel und Audit.
    /// </summary>
    public static (string? Error, string? Exception) Check(string rule, string? reason, string what)
    {
        var why = (reason ?? "").Trim();
        return rule switch
        {
            Off => (null, "Mitautor gibt frei, Regel ausgeschaltet" + (why.Length > 0 ? ". Begründung: " + why : "")),
            Reason when why.Length >= MinReason => (null, "Mitautor gibt frei. Begründung: " + why),
            Reason => ($"Sie haben an {what} mitgeschrieben. Eine Freigabe ist nur mit Begründung (mindestens {MinReason} Zeichen) möglich.", null),
            _ => ($"Sie haben an {what} mitgeschrieben. Freigeben muss eine andere Person.", null),
        };
    }
}
