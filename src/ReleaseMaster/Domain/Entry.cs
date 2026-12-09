namespace ReleaseMaster.Domain;

public static class Statuses
{
    public const string Draft = "Entwurf", Review = "In Prüfung", Approved = "Freigegeben";
    public static readonly string[] All = [Draft, Review, Approved];
}

/// <summary>Ein Eintrag, wie er in der Datenbank steht.</summary>
public sealed record Entry(
    long Id, long ReleaseId, string Status, string Category, string Title, string Description,
    string TextBusiness, string TextTech, string Impact, string Reference, string Owner, string TestEvidence,
    string Rollback, string ImpactLevel, string Downtime, long Rev, string LockedBy, string LockedUntil, string TextMgmt = "",
    string CabException = "", string CabExceptionBy = "", string CabExceptionAt = "", bool SpecialTest = false, string TestHint = "",
    string Origin = "", string ConfirmedBy = "", string ConfirmedAt = "")
{
    public const string Columns =
        "id, release_id, status, category, title, description, text_business, text_tech, impact, reference, owner, " +
        "test_evidence, rollback, impact_level, downtime, rev, locked_by, locked_until, text_mgmt, cab_exception, cab_exception_by, cab_exception_at, special_test, test_hint, origin, confirmed_by, confirmed_at";

    /// <summary>Anzahl Spalten in <see cref="Columns"/>: weitere Spalten einer Abfrage beginnen bei diesem Index.</summary>
    public static readonly int ColumnCount = Columns.Split(", ").Length;

    public static Entry Read(Microsoft.Data.Sqlite.SqliteDataReader r) => new(
        r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6),
        r.GetString(7), r.GetString(8), r.GetString(9), r.GetString(10), r.GetString(11), r.GetString(12),
        r.GetString(13), r.GetString(14), r.GetInt64(15), r.GetString(16), r.GetString(17), r.GetString(18),
        r.GetString(19), r.GetString(20), r.GetString(21), r.GetInt64(22) != 0, r.GetString(23), r.GetString(24), r.GetString(25), r.GetString(26));

    public string Risk => Domain.Risk.Level(ImpactLevel, Downtime, Rollback);

    /// <summary>Bewusst ohne CAB-Freigabe im Release: das Gate «Heat-Changes vom CAB genehmigt» zählt den Eintrag als erledigt.</summary>
    public bool CabExempt => !string.IsNullOrWhiteSpace(CabException);

    /// <summary>Vom Autopiloten vorgeschlagen und noch von keiner Person bestätigt.</summary>
    public bool Unconfirmed => Origin.Length > 0 && ConfirmedAt.Length == 0;

    /// <summary>Ist der Eintrag gerade von jemand anderem gesperrt?</summary>
    public bool LockedFor(string user, DateTime now) =>
        LockedBy.Length > 0 && !LockedBy.Equals(user, StringComparison.OrdinalIgnoreCase)
        && DateTime.TryParse(LockedUntil, null, System.Globalization.DateTimeStyles.RoundtripKind, out var until) && until > now;
}

/// <summary>Prüft, ob ein Eintrag alles hat, was für die Freigabe nötig ist.</summary>
public static class Completeness
{
    public const string Ticket = "Heat-Ticket", Test = "Testnachweis", Owner = "Verantwortliche Person", Rollback = "Rollback";

    public static string[] Gaps(Entry e)
    {
        var gaps = new List<string>();
        if (string.IsNullOrWhiteSpace(e.Reference)) gaps.Add(Ticket);
        if (string.IsNullOrWhiteSpace(e.TestEvidence)) gaps.Add(Test);
        if (string.IsNullOrWhiteSpace(e.Owner)) gaps.Add(Owner);
        if (string.IsNullOrWhiteSpace(e.Rollback)) gaps.Add(Rollback);
        return gaps.ToArray();
    }
}
