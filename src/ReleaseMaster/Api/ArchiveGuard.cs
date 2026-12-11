using System.Text.RegularExpressions;

namespace ReleaseMaster.Api;

/// <summary>
/// Ein archiviertes Release ist abgeschlossen: kein Schreibweg ändert es mehr (Einträge, Applikationen, Empfänger,
/// Termin, Go-Live-Ablauf, Kommentare). Zentral geprüft, damit ein neuer Endpunkt die Sperre nicht vergessen kann.
/// Erlaubt bleiben: Release Notes verschicken und erinnern, Soll/Ist nach dem Go-Live, Bearbeitungssperre lösen,
/// Löschen im Vier-Augen-Prinzip durch Administrierende (ArchiveDeleteApi).
/// </summary>
public static partial class ArchiveGuard
{
    public const string Message = "Das Release ist archiviert und lässt sich nicht mehr ändern.";
    public const string DeletePending = "Für dieses Release ist die Löschung beantragt. Bis sie bestätigt, abgelehnt oder zurückgezogen ist, lässt es sich nicht ändern.";

    /// <summary>Solange eine Löschung beantragt ist, bleibt der Stand eingefroren: Die zweite Person bestätigt genau das,
    /// was beantragt wurde. Erlaubt sind nur Bestätigen, Ablehnen und Zurückziehen.</summary>
    private static readonly HashSet<string> AllowedWhilePending = new(StringComparer.OrdinalIgnoreCase) { "delete-request", "delete-confirm" };

    [GeneratedRegex(@"^/api/releases/(\d{1,18})/(.+?)/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReleasePath();
    [GeneratedRegex(@"^/api/entries/(\d{1,18})(/.*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EntryPath();
    [GeneratedRegex(@"^/api/recipients/(\d{1,18})/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RecipientPath();

    private static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase) { "send", "remind", "verify/read", "verify/seal", "delete-request", "delete-confirm" };

    /// <summary>Wahr, wenn die schreibende Anfrage ein archiviertes Release ändern würde (oder eines mit offenem Löschantrag).</summary>
    public static bool Blocks(Db db, string method, string path) => Reason(db, method, path) is not null;

    /// <summary>Warum die schreibende Anfrage abgelehnt wird, oder null.</summary>
    public static string? Reason(Db db, string method, string path)
    {
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method)) return null;
        string sql; long id; bool archivedOk, pendingOk;
        if (ReleasePath().Match(path) is { Success: true } r)
        {
            archivedOk = Allowed.Contains(r.Groups[2].Value);
            pendingOk = AllowedWhilePending.Contains(r.Groups[2].Value);
            (sql, id) = ("SELECT archived_at, delete_requested_by FROM releases WHERE id=$a", long.Parse(r.Groups[1].Value));
        }
        else if (EntryPath().Match(path) is { Success: true } e)
        {
            archivedOk = pendingOk = e.Groups[2].Value.TrimEnd('/').Equals("/unlock", StringComparison.OrdinalIgnoreCase);
            (sql, id) = ("SELECT r.archived_at, r.delete_requested_by FROM entries e JOIN releases r ON r.id=e.release_id WHERE e.id=$a", long.Parse(e.Groups[1].Value));
        }
        else if (RecipientPath().Match(path) is { Success: true } p)
        {
            archivedOk = pendingOk = false;
            (sql, id) = ("SELECT r.archived_at, r.delete_requested_by FROM recipients x JOIN releases r ON r.id=x.release_id WHERE x.id=$a", long.Parse(p.Groups[1].Value));
        }
        else return null;
        if (archivedOk && pendingOk) return null;
        if (db.Query(sql, x => (Archived: x.GetString(0), Pending: x.GetString(1)), id) is not [var state, ..]) return null;
        if (state.Pending.Length > 0 && !pendingOk) return DeletePending;
        return state.Archived.Length > 0 && !archivedOk ? Message : null;
    }
}
