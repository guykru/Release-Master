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

    [GeneratedRegex(@"^/api/releases/(\d{1,18})/(.+?)/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReleasePath();
    [GeneratedRegex(@"^/api/entries/(\d{1,18})(/.*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EntryPath();
    [GeneratedRegex(@"^/api/recipients/(\d{1,18})/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RecipientPath();

    private static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase) { "send", "remind", "verify/read", "verify/seal", "delete-request", "delete-confirm" };

    /// <summary>Wahr, wenn die schreibende Anfrage ein archiviertes Release ändern würde.</summary>
    public static bool Blocks(Db db, string method, string path)
    {
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method)) return false;
        string sql; long id;
        if (ReleasePath().Match(path) is { Success: true } r)
        {
            if (Allowed.Contains(r.Groups[2].Value)) return false;
            (sql, id) = ("SELECT archived_at FROM releases WHERE id=$a", long.Parse(r.Groups[1].Value));
        }
        else if (EntryPath().Match(path) is { Success: true } e)
        {
            if (e.Groups[2].Value.TrimEnd('/').Equals("/unlock", StringComparison.OrdinalIgnoreCase)) return false;
            (sql, id) = ("SELECT r.archived_at FROM entries e JOIN releases r ON r.id=e.release_id WHERE e.id=$a", long.Parse(e.Groups[1].Value));
        }
        else if (RecipientPath().Match(path) is { Success: true } p)
            (sql, id) = ("SELECT r.archived_at FROM recipients x JOIN releases r ON r.id=x.release_id WHERE x.id=$a", long.Parse(p.Groups[1].Value));
        else return false;
        return db.Query(sql, x => x.GetString(0), id).FirstOrDefault() is { Length: > 0 };
    }
}
